using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Showflow.Core;
using Showflow.Storage;
using static Showflow.Media.FFmpeg;

namespace Showflow.Media.Capture;

public sealed record RecordingOptions(CaptureSource Source)
{
    public AudioDevice? Microphone { get; init; }
    public AudioDevice? SystemAudio { get; init; }
    public int FrameRate { get; init; } = 30;
    public bool HighQuality { get; init; }
    public PointerMode Pointer { get; init; } = PointerMode.Redrawn;
    /// <summary>Note keyboard shortcuts (only ones with Ctrl, Alt or Win/Super) to show as key badges.</summary>
    public bool Shortcuts { get; init; }
    /// <summary>The webcam, recorded as a second picture, and how its bubble starts out.</summary>
    public CameraDevice? Camera { get; init; }
    public CameraStyle CameraStyle { get; init; } = new();
    /// <summary>Only this part of the screen, when recording a region.</summary>
    public AreaRect? Area { get; init; }
}
/// <summary>
/// Redrawn: left out of the picture and drawn by Showflow, sharp at any zoom and changeable later.
/// InVideo: recorded as part of the picture. Hidden: not shown at all.
/// </summary>
public enum PointerMode { Redrawn, InVideo, Hidden }
public enum RecorderState { Idle, Starting, Recording, Paused, Stopping }

/// <summary>
/// Records picture and sound into one Matroska file with separate tracks. Everything shares one clock, and the
/// file stays readable if the computer or Showflow dies part-way. Each pause closes the current part, so nothing
/// at all is captured while paused; the parts are joined without re-encoding at the end.
/// </summary>
public sealed class Recorder(LocalProjectStore store) : IDisposable
{
    private const long StopBelow = 500L << 20;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private RecordingOptions _options = null!;
    private RecordingProject _project = null!;
    private FileStream? _lock;
    private Process? _ffmpeg;
    private Task<string> _log = Task.FromResult("");
    private WaylandHelper? _wayland;
    /// <summary>Decided when recording starts: the pointer is left out of the picture to be redrawn.</summary>
    private bool _redraw;
    private bool CursorInPicture => _options.Pointer == PointerMode.InVideo || _options.Pointer == PointerMode.Redrawn && !_redraw;
    private FramePump? _pump;
    /// <summary>Tests: an FFmpeg source to record through the frame pump instead of the real screen.</summary>
    internal string? TestSource { get; set; }
    private readonly List<IDisposable> _audio = [];
    private CursorTracker? _cursor;
    private string? _token;
    private (int W, int H)? _size;
    private string? _windowsBackend;
    private TimeSpan _before;
    private long _partStart;
    private CancellationTokenSource? _watch;

    public RecorderState State { get; private set; }
    public bool IsBusy => State != RecorderState.Idle;
    /// <summary>Recorded time so far, not counting pauses.</summary>
    public TimeSpan Elapsed => State == RecorderState.Recording ? _before + PartElapsed : _before;
    private TimeSpan PartElapsed => TimeSpan.FromMicroseconds(Now() - _partStart);
    private static long Now() => (DateTime.UtcNow - DateTime.UnixEpoch).Ticks / 10;
    public long FreeBytes { get; private set; } = long.MaxValue;
    /// <summary>Recording ended without being asked to. Whatever was recorded has been saved.</summary>
    public event Action<RecordingProject?, string>? Interrupted;
    /// <summary>Called when the source is known and capture is about to begin, so the application can get out of the picture.</summary>
    public Func<Task>? BeforeCapture { get; set; }
    /// <summary>Which capture method is in use, for diagnostics.</summary>
    public string Backend { get; private set; } = "";
    /// <summary>Why a preferred capture method was not used, if that happened.</summary>
    public string? FallbackReason { get; private set; }

    public async Task StartAsync(RecordingOptions options, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (State != RecorderState.Idle) throw new InvalidOperationException("Already recording.");
            State = RecorderState.Starting;
            (_options, _token, _size, _windowsBackend, _before) = (options, null, null, null, TimeSpan.Zero);
            _project = new RecordingProject { Title = $"Recording {DateTime.Now.ToString("d MMM, HH:mm", CultureInfo.InvariantCulture)}", State = ProjectState.Recording, FrameRate = options.FrameRate };
            Directory.CreateDirectory(store.FolderOf(_project.Id));
            CheckDisk();
            if (FreeBytes < StopBelow) throw new MediaException("There is less than 500 MB free where recordings are saved.");
            _lock = new FileStream(LockPath(store, _project.Id), FileMode.Create, FileAccess.ReadWrite, FileShare.None);
            _cursor = new CursorTracker(options.Source, () => State == RecorderState.Recording ? Elapsed : null, options.Shortcuts, Region);
            // On Wayland, whether the desktop can send the pointer separately is only known once it answers.
            _redraw = options.Pointer == PointerMode.Redrawn && (CursorTracker.CanRedraw || CaptureSources.IsWayland && TestSource is null);
            await StartPartAsync(ct);
            _cursor.Start();
        }
        catch
        {
            await AbandonAsync();
            throw;
        }
        finally { _gate.Release(); }
    }

    /// <summary>The part of a screen being recorded; null for a whole screen or a window.</summary>
    private AreaRect? Region => _options.Source.Kind == SourceKind.Monitor && _options.Area is { IsWhole: false } a ? a : null;

    /// <summary>The size of the recording's second picture (the camera), if it has one.</summary>
    internal static async Task<(int W, int H)?> CameraSizeAsync(string media)
    {
        var text = await FFmpeg.DescribeAsync("-hide_banner", "-i", media);
        var videos = System.Text.RegularExpressions.Regex.Matches(text, @"Stream #\d+:\d+[^\n]*Video:[^\n]*?(\d{2,5})x(\d{2,5})");
        return videos.Count >= 2 ? (int.Parse(videos[1].Groups[1].Value), int.Parse(videos[1].Groups[2].Value)) : null;
    }

    private static string LockPath(LocalProjectStore store, Guid id) => Path.Combine(store.FolderOf(id), "recording.lock");

    private async Task AbandonAsync()
    {
        ReleaseSources();
        _cursor?.Dispose();
        _lock?.Dispose(); _lock = null;
        State = RecorderState.Idle;
        await Task.Yield();
        try { store.Delete(_project.Id); } catch (IOException) { }
    }

    private async Task StartPartAsync(CancellationToken ct)
    {
        var name = $"part-{_project.Segments.Count + 1:000}.mkv";
        var path = Path.Combine(store.FolderOf(_project.Id), name);
        var attempts = TestSource is not null ? ["gfxcapture"] : OperatingSystem.IsWindows() ? (_windowsBackend is null ? new[] { "gfxcapture", "gdigrab" } : [_windowsBackend])
            : [CaptureSources.IsWayland ? "pipewire" : "x11grab"];
        for (var i = 0; ; i++)
            try
            {
                await LaunchAsync(attempts[i], path, ct);
                Backend = attempts[i];
                if (OperatingSystem.IsWindows()) _windowsBackend = attempts[i];
                break;
            }
            catch (MediaException e) when (i + 1 < attempts.Length) { FallbackReason = $"{attempts[i]}: {e.Message}"; ReleaseSources(); File.Delete(path); }
        _project = _project with { Segments = [.. _project.Segments, name] };
        await store.SaveAsync(_project, ct); // from here on an interrupted recording can be recovered
        State = RecorderState.Recording;
        _watch = new CancellationTokenSource();
        _ = WatchAsync(_ffmpeg!, _watch.Token);
    }

    private async Task LaunchAsync(string backend, string path, CancellationToken ct)
    {
        var (o, s) = (_options, _options.Source);
        var fps = o.FrameRate.ToString();
        var input = new List<string>();
        var crop = ""; // a region cut from a whole shared screen
        switch (backend)
        {
            case "pipewire":
                int w, h; string token;
                for (var attempt = 1; ; attempt++)
                {
                    _wayland = new WaylandHelper(s.Kind, o.FrameRate, o.Pointer != PointerMode.Hidden, _token, metadata: _redraw);
                    var helper = _wayland;
                    helper.CursorMoved += (x, y, cw, ch, visible) => _cursor?.Feed(x, y, cw, ch, visible, helper.Shape);
                    helper.CursorPicture += (pixels, pw, ph, hx, hy, rgba) => helper.Shape = _cursor?.FeedPicture(pixels, pw, ph, hx, hy, rgba) ?? 0;
                    try
                    {
                        (w, h, token) = await _wayland.ReadyAsync(ct);
                        if (_redraw && _wayland.CursorMode != "metadata") _redraw = false; // the desktop put the pointer in the picture after all
                        break;
                    }
                    catch (NoPictureException e) when (attempt < (WaylandHelper.UsesTestSource ? 5 : 3) && (_token is { Length: > 0 } || WaylandHelper.UsesTestSource)) // can be opened again without asking again
                    {
                        FallbackReason = $"pipewire attempt {attempt}: {e.Message}";
                        _wayland.Dispose(); _wayland = null;
                    }
                }
                _token = token;
                if (Region is { } pr) { var (cx, cy, cw, ch) = pr.In(w, h); crop = $"crop={cw}:{ch}:{cx}:{cy},"; }
                input.AddRange(["-use_wallclock_as_timestamps", "1", "-thread_queue_size", "8", "-f", "rawvideo", "-pixel_format", "bgr0", "-video_size", $"{w}x{h}", "-framerate", "1000", "-i", _wayland.Fifo]);
                break;
            case "x11grab":
                input.AddRange(["-thread_queue_size", "64", "-f", "x11grab", "-framerate", fps, "-draw_mouse", CursorInPicture ? "1" : "0"]);
                var display = Environment.GetEnvironmentVariable("DISPLAY") ?? throw new MediaException("No display was found to record.");
                if (s.Kind == SourceKind.Window) input.AddRange(["-window_id", s.Handle.ToString(), "-i", display]);
                else if (Region is { } xr) { var (ax, ay, aw, ah) = xr.In(s.Width, s.Height); input.AddRange(["-video_size", $"{aw}x{ah}", "-i", $"{display}+{s.X + ax},{s.Y + ay}"]); }
                else input.AddRange(["-video_size", $"{s.Width}x{s.Height}", "-i", $"{display}+{s.X},{s.Y}"]);
                break;
            case "gfxcapture":
                _pump = new FramePump(TestSource ?? $"gfxcapture={(s.Kind == SourceKind.Window ? "hwnd" : "hmonitor")}={s.Handle}:capture_cursor={(CursorInPicture ? 1 : 0)}:max_framerate={fps},hwdownload,format=bgra", o.FrameRate);
                var (pw, ph) = await _pump.ReadyAsync(ct);
                if (Region is { } gr) { var (cx, cy, cw, ch) = gr.In(pw, ph); crop = $"crop={cw}:{ch}:{cx}:{cy},"; }
                input.AddRange(["-use_wallclock_as_timestamps", "1", "-thread_queue_size", "8", "-f", "rawvideo", "-pixel_format", "bgr0", "-video_size", $"{pw}x{ph}", "-framerate", "1000", "-i", _pump.Url]);
                break;
            case "gdigrab":
                input.AddRange(["-thread_queue_size", "64", "-f", "gdigrab", "-framerate", fps, "-draw_mouse", CursorInPicture ? "1" : "0"]);
                if (s.Kind == SourceKind.Window) input.AddRange(["-i", $"hwnd=0x{s.Handle:x}"]);
                else if (Region is { } dr) { var (ax, ay, aw, ah) = dr.In(s.Width, s.Height); input.AddRange(["-offset_x", $"{s.X + ax}", "-offset_y", $"{s.Y + ay}", "-video_size", $"{aw}x{ah}", "-i", "desktop"]); }
                else input.AddRange(["-offset_x", $"{s.X}", "-offset_y", $"{s.Y}", "-video_size", $"{s.Width}x{s.Height}", "-i", "desktop"]);
                break;
        }
        var tracks = new[] { (Device: o.Microphone, Title: "Microphone", Channels: "1"), (Device: o.SystemAudio, Title: "System audio", Channels: "2") }.Where(t => t.Device is not null).ToList();
        foreach (var t in tracks)
            if (OperatingSystem.IsWindows())
            {
                WindowsAudio a;
                try { a = new WindowsAudio(t.Device!); _audio.Add(a); a.Start(); }
                catch (Exception e) when (e is not MediaException) { throw new MediaException($"{t.Title} “{t.Device!.Name}” could not be opened: {e.Message}"); }
                input.AddRange(a.InputArguments);
            }
            else input.AddRange(["-thread_queue_size", "1024", "-use_wallclock_as_timestamps", "1", "-f", "pulse", "-name", "Showflow", "-sample_rate", "48000", "-channels", t.Channels, "-fragment_size", "3840", "-i", t.Device!.Id]);

        var cameraInput = -1;
        if (o.Camera is { } cam) { cameraInput = 1 + tracks.Count; input.AddRange(CameraFeed.InputArguments(cam)); }
        if (BeforeCapture is { } hide) await hide();
        // One origin for every track. Gaps at the start are filled with the first frame and with silence.
        _partStart = Now();
        var origin = (_partStart / 1e6).ToString("0.000000", CultureInfo.InvariantCulture);
        var fit = _size is var (fw, fh) // later parts must match the first one to be joined
            ? $"scale={fw}:{fh}:force_original_aspect_ratio=decrease,pad={fw}:{fh}:-1:-1," : "crop=trunc(iw/2)*2:trunc(ih/2)*2:0:0,";
        var args = new List<string> { "-loglevel", "warning", "-nostats", "-y", "-copyts" };
        args.AddRange(input);
        args.AddRange(["-map", "0:v:0", "-filter:v:0", $"setpts=PTS-{origin}/TB" +
            $",fps={fps}:start_time=0,{crop}{fit}{Exporter.ToYuv},format={(o.HighQuality ? "yuv444p" : "yuv420p")}"]);
        for (var i = 0; i < tracks.Count; i++)
            args.AddRange(["-map", $"{i + 1}:a:0", $"-filter:a:{i}", AudioClock(origin), $"-metadata:s:a:{i}", "title=" + tracks[i].Title]);
        // The camera: the second picture, on the same clock as the screen, at most 720 lines.
        if (cameraInput > 0)
            args.AddRange(["-map", $"{cameraInput}:v:0", "-filter:v:1", (o.Camera!.Id.StartsWith("test:", StringComparison.Ordinal) ? "setpts=PTS-STARTPTS" : $"setpts=PTS-{origin}/TB") +
                $",fps={fps}:start_time=0,scale=-2:'min(720,ih)',format=yuv420p", "-metadata:s:v:1", "title=Camera"]);
        // High quality keeps every pixel's colour (4:4:4): coloured text stays crisp when the camera zooms in.
        // Exports are always 4:2:0, which every player can open.
        args.AddRange(["-c:v", "libx264", "-preset", o.HighQuality ? "veryfast" : "ultrafast", "-crf", o.HighQuality ? "15" : "19", "-g", fps, "-bf", "0", .. Exporter.ColorTags,
            "-c:a", "pcm_s16le", "-flush_packets", "1", "-cluster_time_limit", "1000", "-f", "matroska", path]);
        _ffmpeg = FFmpeg.Start(args, input: true);
        _log = _ffmpeg.StandardError.ReadToEndAsync(CancellationToken.None);

        // "Started" means that picture data is really reaching the disk.
        for (var wait = Stopwatch.StartNew(); ; await Task.Delay(50, ct))
        {
            if (_ffmpeg.HasExited) throw new MediaException("Recording could not start. " + Summary(await _log));
            if (File.Exists(path) && new FileInfo(path).Length > 4096) return;
            if (wait.Elapsed > TimeSpan.FromSeconds(12)) throw new MediaException("Recording could not start: no picture arrived from the screen.");
        }
    }

    /// <summary>
    /// Sound is placed by when its first samples arrived and then by counting samples, so it is never cut or
    /// stretched because the computer was busy for a moment. Only a lasting difference from the clock (lost data, or
    /// a sound card running fast or slow over a long recording) is corrected, once it averages more than 60 ms.
    /// FFmpeg's own "async" compensation was tried first and replaced half a second of speech with silence.
    /// </summary>
    private static string AudioClock(string origin) =>
        $"asetpts='st(1,PTS-{origin}/TB-NB_SAMPLES-N-ld(0));if(eq(N,0),st(0,ld(1)),st(2,ld(2)*0.995+ld(1)*0.005));" +
        "if(gt(abs(ld(2)),0.06/TB),st(0,ld(0)+ld(2))+st(2,0));ld(0)+N',aresample=48000:async=1:min_hard_comp=0.05:first_pts=0";

    private async Task WatchAsync(Process ffmpeg, CancellationToken ct)
    {
        try
        {
            for (var tick = 0; ; tick++)
            {
                await Task.Delay(250, ct);
                string? why = null;
                if (ffmpeg.HasExited) why = _options.Source.Kind == SourceKind.Window
                    ? "Recording stopped because the window was closed or can no longer be recorded."
                    : "Recording stopped: " + Summary(await _log);
                else if ((_wayland?.Closed ?? _pump?.Closed) is { } closed) why = closed;
                else if (tick % 20 == 0) { CheckDisk(); if (FreeBytes < StopBelow) why = "Recording stopped because the disk is almost full."; }
                if (why is null) continue;
                RecordingProject? saved = null;
                try { saved = await StopAsync(); } catch (Exception e) when (e is MediaException or IOException) { why += " " + e.Message; }
                Interrupted?.Invoke(saved, why);
                return;
            }
        }
        catch (OperationCanceledException) { }
        catch (InvalidOperationException) { } // stopped normally at the same moment
    }

    private void CheckDisk()
    {
        try { FreeBytes = new DriveInfo(Path.GetFullPath(store.RootDirectory)).AvailableFreeSpace; }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { FreeBytes = long.MaxValue; }
    }

    private async Task EndPartAsync()
    {
        _watch?.Cancel();
        var p = _ffmpeg!;
        var elapsed = PartElapsed;
        if (!p.HasExited)
        {
            try { await p.StandardInput.WriteAsync('q'); await p.StandardInput.FlushAsync(); } catch (IOException) { }
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try { await p.WaitForExitAsync(limit.Token); }
            catch (OperationCanceledException) { Kill(p); } // the file is still readable: Matroska needs no ending
        }
        ReleaseSources();
        var path = Path.Combine(store.FolderOf(_project.Id), _project.Segments[^1]);
        var info = await ProbeAsync(path);
        _before += info.Duration > TimeSpan.Zero ? info.Duration : elapsed;
        if (_size is null && info.HasVideo) _size = (info.Width, info.Height);
    }

    private void ReleaseSources()
    {
        if (_ffmpeg is not null) { Kill(_ffmpeg); _ffmpeg.Dispose(); _ffmpeg = null; }
        foreach (var a in _audio) a.Dispose();
        _audio.Clear();
        _wayland?.Dispose(); _wayland = null;
        _pump?.Dispose(); _pump = null;
    }

    public async Task PauseAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (State != RecorderState.Recording) return;
            State = RecorderState.Stopping;
            await EndPartAsync();
            State = RecorderState.Paused;
        }
        finally { _gate.Release(); }
    }

    public async Task ResumeAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (State != RecorderState.Paused) return;
            State = RecorderState.Starting;
            try { await StartPartAsync(ct); }
            catch { ReleaseSources(); State = RecorderState.Paused; throw; }
        }
        finally { _gate.Release(); }
    }

    public void AddMarker(string? label = null)
    {
        if (State is not (RecorderState.Recording or RecorderState.Paused)) return;
        var n = _project.Events.OfType<MarkerEvent>().Count() + 1;
        _project = _project with { Events = [.. _project.Events, new MarkerEvent { Start = Elapsed, Label = label ?? $"Step {n}" }] };
        _ = store.SaveAsync(_project);
    }

    public async Task<RecordingProject> StopAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (State is not (RecorderState.Recording or RecorderState.Paused)) throw new InvalidOperationException("Not recording.");
            var running = State == RecorderState.Recording;
            State = RecorderState.Stopping;
            if (running) await EndPartAsync();
            _cursor!.Dispose();
            lock (_cursor.Samples)
            {
                // The click on Showflow's own Stop button is not part of the walkthrough.
                var clicks = _cursor.Clicks.Where(c => c.Start < _before - TimeSpan.FromSeconds(0.6)).ToList();
                var keys = _cursor.Keys.Where(k => k.Start < _before - TimeSpan.FromSeconds(0.3)).ToList();
                _project = _project with { Events = [.. _project.Events, .. clicks, .. keys] };
                if (_cursor.Samples.Count > 1)
                {
                    File.WriteAllText(Path.Combine(store.FolderOf(_project.Id), "cursor.json"), JsonSerializer.Serialize(_cursor.Samples));
                    _project = _project with { CursorTrack = "cursor.json" };
                }
                // The pointer was left out of the picture: Showflow draws it, from what was noted while recording.
                if (_redraw && _cursor.Samples.Count > 0)
                {
                    lock (_cursor.Pictures) PointerArt.Save(store.FolderOf(_project.Id), _cursor.Pictures);
                    _project = _project with { PointerRedrawn = true, PointerPixels = _cursor.PointerPixels, CursorTrack = "cursor.json" };
                    if (_cursor.Samples.Count == 1) File.WriteAllText(Path.Combine(store.FolderOf(_project.Id), "cursor.json"), JsonSerializer.Serialize(_cursor.Samples));
                }
            }
            var finished = await FinishAsync(store, _project, remux: false);
            if (_options.Camera is not null && store.MediaPath(finished) is { } media && await CameraSizeAsync(media) is var (cw, ch))
            {
                finished = finished with { Camera = _options.CameraStyle with { Aspect = (double)cw / ch } };
                await store.SaveAsync(finished);
            }
            return finished;
        }
        finally
        {
            ReleaseSources();
            _lock?.Dispose(); _lock = null;
            try { File.Delete(LockPath(store, _project.Id)); } catch (IOException) { }
            State = RecorderState.Idle;
            _gate.Release();
        }
    }

    private static async Task<RecordingProject> FinishAsync(LocalProjectStore store, RecordingProject p, bool remux)
    {
        var folder = store.FolderOf(p.Id);
        var parts = new List<string>();
        foreach (var s in p.Segments.Select(n => Path.GetFileName(n)))
            if (File.Exists(Path.Combine(folder, s)) && (await ProbeAsync(Path.Combine(folder, s))).HasVideo) parts.Add(s);
        if (parts.Count == 0) throw new MediaException("No picture was recorded.");
        var final = Path.Combine(folder, "recording.mkv");
        if (parts.Count == 1 && !remux) File.Move(Path.Combine(folder, parts[0]), final, overwrite: true);
        else
        {
            var list = Path.Combine(folder, "parts.txt");
            await File.WriteAllLinesAsync(list, parts.Select(s => $"file '{s}'"));
            await RunAsync(["-y", "-f", "concat", "-safe", "0", "-i", list, "-map", "0", "-c", "copy", final]);
            File.Delete(list);
        }
        p = await DescribeRecordingAsync(p with { ScreenRecording = "recording.mkv" }, final);
        p = p with { State = ProjectState.Ready, Segments = [] };
        await store.SaveAsync(p);
        foreach (var s in parts) File.Delete(Path.Combine(folder, s)); // only after the joined file and project are safe
        return p;
    }

    /// <summary>Fills in size, length and sound tracks from the file itself.</summary>
    public static async Task<RecordingProject> DescribeRecordingAsync(RecordingProject p, string file)
    {
        var info = await ProbeAsync(file);
        if (!info.HasVideo) throw new MediaException("This file has no video in it.");
        if (info.Duration <= TimeSpan.Zero) throw new MediaException("This video's length could not be read.");
        return p with
        {
            Width = info.Width, Height = info.Height, FrameRate = info.FrameRate, Duration = info.Duration,
            AudioTracks = p.AudioTracks.Count == info.Audio.Count ? p.AudioTracks : info.Audio.Select((a, i) => new AudioTrack(i,
                a.Title switch { "Microphone" => AudioKind.Microphone, "System audio" => AudioKind.System, _ => AudioKind.Other }, a.Title ?? $"Audio {i + 1}")).ToList()
        };
    }

    /// <summary>Finishes recordings that were cut off by a crash or power loss. Skips any that are still being made.</summary>
    public static async Task<IReadOnlyList<(RecordingProject Project, string? Error)>> RecoverAsync(LocalProjectStore store)
    {
        var results = new List<(RecordingProject, string?)>();
        foreach (var p in (await store.ListAsync()).Where(p => p.State == ProjectState.Recording))
        {
            FileStream held;
            try { held = new FileStream(LockPath(store, p.Id), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { continue; }
            using (held)
                try { results.Add((await FinishAsync(store, p with { Title = p.Title + " (recovered)" }, remux: true), null)); }
                catch (Exception e) when (e is MediaException or IOException) { results.Add((p, e.Message)); }
            try { File.Delete(LockPath(store, p.Id)); } catch (IOException) { }
        }
        return results;
    }

    public void Dispose() { _watch?.Cancel(); ReleaseSources(); _cursor?.Dispose(); _lock?.Dispose(); }
}
