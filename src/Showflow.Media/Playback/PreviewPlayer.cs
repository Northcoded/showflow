using System.Diagnostics;
using System.Threading.Channels;
using Showflow.Core;
using static Showflow.Media.FFmpeg;

namespace Showflow.Media.Playback;

/// <summary>A frame; with a camera, its picture is under the screen picture in <see cref="Pixels"/> (see <see cref="CameraFeed"/>).</summary>
public sealed record PreviewFrame(byte[] Pixels, int Width, int Height, TimeSpan Time);

/// <summary>
/// Plays and scrubs the recording inside Showflow. Frames come out undecorated; the view draws the markup with
/// the same <see cref="Compositor"/> the export uses. Sound is the clock, so picture follows sound.
/// Call from one thread; <see cref="FrameReady"/> may arrive on any thread.
/// </summary>
public sealed class PreviewPlayer : IAsyncDisposable
{
    private readonly string _file;
    private RecordingProject _project;
    private readonly int _width, _height;
    /// <summary>
    /// Playing decodes bigger than scrubbing: zooms crop from these frames, so a 720p frame zoomed in 2× would show
    /// only 360 lines of the screen. Up to 1440p keeps zooms sharp while playing without choking the machine.
    /// </summary>
    private readonly int _playWidth, _playHeight;
    private readonly double _fps;
    private CancellationTokenSource? _playing;
    private Task _playTask = Task.CompletedTask;
    private TimeSpan? _wanted;
    private Task _seeker = Task.CompletedTask;
    private readonly object _seekLock = new();
    private readonly CancellationTokenSource _closed = new();
    private long _position;

    public event Action<PreviewFrame>? FrameReady;
    public event Action? StateChanged;
    public event Action<string>? Failed;
    public bool IsPlaying { get; private set; }
    /// <summary>False when no sound device could be opened; playback then runs silently.</summary>
    public bool HasSound { get; private set; } = true;
    public TimeSpan Position { get => new(Interlocked.Read(ref _position)); private set => Interlocked.Exchange(ref _position, value.Ticks); }
    public double Rate { get; private set; } = 1;
    public TimeSpan FrameLength => TimeSpan.FromSeconds(1 / _fps);
    /// <summary>The paused picture's size: the recording's own, up to 4K.</summary>
    private (int Width, int Height) FullSize
    {
        get
        {
            var h = Math.Min(2160, _project.Height) & ~1;
            return (Math.Max(2, (int)Math.Round((double)_project.Width * h / _project.Height) & ~1), h);
        }
    }

    public const int PlayHeight = 1440;
    public PreviewPlayer(RecordingProject project, string file, int maxHeight = 720)
    {
        (_project, _file) = (project, file);
        _fps = Math.Min(30, project.FrameRate > 0 ? project.FrameRate : 30);
        _height = Math.Min(maxHeight, project.Height) & ~1;
        _width = Math.Max(2, (int)Math.Round((double)project.Width * _height / project.Height) & ~1);
        (_playWidth, _playHeight) = PreviewPlayerSizes.Play(project.Width, project.Height);
    }

    /// <summary>Uses new cuts, speeds and volumes; restarts playback only if what is playing changed.</summary>
    public async Task UpdateAsync(RecordingProject p)
    {
        var audible = !p.AudioTracks.SequenceEqual(_project.AudioTracks) || !Timeline.ClipsOf(p).SequenceEqual(Timeline.ClipsOf(_project)) ||
                      !p.Events.OfType<VoiceoverEvent>().SequenceEqual(_project.Events.OfType<VoiceoverEvent>());
        _project = p;
        if (audible && IsPlaying) { await PauseAsync(); Play(); }
    }

    public async Task SeekAsync(TimeSpan t)
    {
        var resume = IsPlaying;
        if (resume) await PauseAsync();
        Position = TimeSpan.FromTicks(Math.Clamp(t.Ticks, 0, _project.Duration.Ticks));
        if (resume) { Play(); return; }
        ShowCurrent();
    }

    private ScrubCache? _scrub;
    /// <summary>Small pictures of the whole recording, shown at once while dragging until the exact frame arrives.</summary>
    public void UseScrubCache(ScrubCache cache) => _scrub = cache;

    public void ShowCurrent()
    {
        if (_scrub?.Nearest(Position) is { } quick) FrameReady?.Invoke(quick with { Time = Position });
        lock (_seekLock)
        {
            _wanted = Position;
            if (_seeker.IsCompleted) _seeker = Task.Run(SeekLoopAsync);
        }
    }

    /// <summary>While the user drags, only the newest request is worth decoding.</summary>
    private async Task SeekLoopAsync()
    {
        while (true)
        {
            TimeSpan t;
            lock (_seekLock) { if (_wanted is not { } w) return; t = w; _wanted = null; }
            try
            {
                if (await Frames.GrabAsync(_project, _file, t, _width, _height, _closed.Token) is { } raw && !IsPlaying)
                    FrameReady?.Invoke(new(raw, _width, _height, t));
                // Once the scrubbing stops, the same moment at full size: zoomed-in views then look exactly like the export.
                bool settled; lock (_seekLock) settled = _wanted is null;
                if (settled && !IsPlaying && _project.Height > _height)
                {
                    var (fw, fh) = FullSize;
                    if (await Frames.GrabAsync(_project, _file, t, fw, fh, _closed.Token) is { } sharp && !IsPlaying)
                    {
                        lock (_seekLock) settled = _wanted is null;
                        if (settled) FrameReady?.Invoke(new(sharp, fw, fh, t));
                    }
                }
            }
            catch (OperationCanceledException) { return; }
            catch (MediaException e) { Failed?.Invoke(e.Message); }
        }
    }

    public async Task StepAsync(int frames)
    {
        if (IsPlaying) await PauseAsync();
        var n = Math.Round(Position.TotalSeconds * _fps) + frames;
        await SeekAsync(TimeSpan.FromSeconds(Math.Max(0, n / _fps)));
    }

    public async Task SetRateAsync(double rate)
    {
        var resume = IsPlaying;
        if (resume) await PauseAsync();
        Rate = Math.Clamp(rate, 0.25, 4);
        if (resume) Play();
    }

    public void Play()
    {
        if (IsPlaying || _closed.IsCancellationRequested) return;
        if (Position >= _project.Duration - FrameLength || Timeline.Kept(_project).All(c => c.End <= Position + FrameLength)) Position = TimeSpan.Zero;
        IsPlaying = true;
        var stop = _playing = CancellationTokenSource.CreateLinkedTokenSource(_closed.Token);
        _playTask = Task.Run(async () =>
        {
            try { await RunAsync(_project, stop.Token); }
            catch (OperationCanceledException) { }
            catch (Exception e) when (e is MediaException or IOException) { if (!stop.IsCancellationRequested) Failed?.Invoke(e.Message); }
            finally { IsPlaying = false; StateChanged?.Invoke(); }
        });
        StateChanged?.Invoke();
    }

    public async Task PauseAsync()
    {
        _playing?.Cancel();
        await _playTask;
    }

    /// <summary>One kept stretch of the recording, with its place in what is being played (in seconds, at the chosen rate).</summary>
    private sealed record Section(TimeSpan From, TimeSpan To, double ClipSpeed, double At, double Length);

    private List<Section> Plan(RecordingProject p)
    {
        var list = new List<Section>(); double at = 0;
        foreach (var clip in Timeline.Kept(p))
        {
            if (clip.End <= Position + FrameLength) continue;
            var from = Position > clip.Start ? Position : clip.Start;
            var length = (clip.End - from).TotalSeconds / clip.Speed / Rate;
            list.Add(new(from, clip.End, clip.Speed, at, length));
            at += length;
        }
        return list;
    }

    /// <summary>
    /// Pictures and sound each come from a queue that runs straight across cuts: the next stretch is already being
    /// decoded while the current one plays, and one sound device stays open throughout. So a cut is not heard or seen.
    /// </summary>
    private async Task RunAsync(RecordingProject p, CancellationToken outer)
    {
        var plan = Plan(p);
        if (plan.Count == 0) return;
        using var local = CancellationTokenSource.CreateLinkedTokenSource(outer);
        var ct = local.Token;
        var frames = Channel.CreateBounded<(double At, PreviewFrame Frame)>(14);
        var pictures = Task.Run(() => DecodePicturesAsync(plan, frames.Writer, ct), CancellationToken.None);
        var silent = AudioFilters.Mix(p, 0, "mix") is null && AudioFilters.Takes(p, _file).Count == 0;
        var blocks = Channel.CreateBounded<byte[]>(8);
        var sounds = silent ? Task.CompletedTask : Task.Run(() => DecodeSoundAsync(p, plan, blocks.Writer, ct), CancellationToken.None);
        if (silent) blocks.Writer.Complete();
        AudioOutput? output = null;
        try
        {
            if (!await frames.Reader.WaitToReadAsync(ct)) return;
            if (!silent) { output = AudioOutput.TryOpen(); HasSound = output is not null; }
            if (output is not null) await blocks.Reader.WaitToReadAsync(ct);
            var clock = new Stopwatch(); double soundBase = 0;
            (double At, PreviewFrame Frame)? next = null;
            var total = plan[^1].At + plan[^1].Length;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                while (output is not null && output.CanQueue && blocks.Reader.TryRead(out var block)) output.Queue(block);
                if (output is null) while (blocks.Reader.TryRead(out _)) { }
                double now;
                if (output is not null && (output.QueuedBlocks > 0 || !blocks.Reader.Completion.IsCompleted)) { output.Play(); now = soundBase = output.PlayedSeconds; }
                else { if (!clock.IsRunning) clock.Start(); now = soundBase + clock.Elapsed.TotalSeconds; }

                PreviewFrame? show = null;
                while (true)
                {
                    if (next is null) { if (!frames.Reader.TryRead(out var f)) break; next = f; }
                    if (next.Value.At > now) break;
                    show = next.Value.Frame; next = null;
                }
                if (show is not null) { Position = show.Time; FrameReady?.Invoke(show); }
                if (now >= total || next is null && frames.Reader.Completion.IsCompleted) break;
                await Task.Delay(4, ct);
            }
            Position = plan[^1].To;
        }
        finally { local.Cancel(); output?.Dispose(); await pictures; await sounds; }
    }

    private Process StartPictures(Section s)
    {
        var p = Start(["-loglevel", "error", "-ss", N(s.From), "-i", _file, "-an",
            .. CameraFeed.PictureArgs(_project, $"setpts=PTS/{N(s.ClipSpeed * Rate)},fps={N(_fps)}:start_time=0,tpad=stop=-1:stop_mode=clone", _playWidth, _playHeight),
            "-t", N(s.Length), "-f", "rawvideo", "-pix_fmt", "bgra", "pipe:1"], output: true);
        _ = p.StandardError.ReadToEndAsync(CancellationToken.None);
        return p;
    }

    private async Task DecodePicturesAsync(List<Section> plan, ChannelWriter<(double, PreviewFrame)> output, CancellationToken ct)
    {
        Process? current = null, following = null;
        try
        {
            for (var n = 0; n < plan.Count; n++)
            {
                var s = plan[n];
                current = following ?? StartPictures(s); following = null;
                // Started early: it decodes its first frames and then waits, at no further cost.
                if (n + 1 < plan.Count) following = StartPictures(plan[n + 1]);
                await using (ct.Register(p => Kill((Process)p!), current))
                    for (var i = 0; ; i++)
                    {
                        var raw = new byte[CameraFeed.FrameBytes(_project, _playWidth, _playHeight)];
                        if (!await ReadFrameAsync(current.StandardOutput.BaseStream, raw, ct)) break;
                        await output.WriteAsync((s.At + i / _fps, new(raw, _playWidth, _playHeight, s.From + TimeSpan.FromSeconds(i * s.ClipSpeed * Rate / _fps))), ct);
                    }
                End(current); current = null;
            }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException or InvalidOperationException) { }
        finally { End(current); End(following); output.TryComplete(); }
    }

    private Process StartSound(RecordingProject p, Section s)
    {
        // New takes play at natural speed whatever the picture does, so they are added after the clip's own speed.
        var start = Timeline.ToOutput(p, s.From); var end = start + (s.To - s.From) / s.ClipSpeed;
        var takes = AudioFilters.Takes(p, _file).Where(t => t.At < end && t.At + t.Take.TakeLength > start).ToList();
        var graph = $"{AudioFilters.Mix(p, 0, "mix", s.From) ?? "anullsrc=r=48000:cl=stereo[mix]"};[mix]{AudioFilters.Tempo(s.ClipSpeed)}[clip]";
        if (takes.Count > 0) graph += ";" + AudioFilters.Overlay(takes, "clip", 1, start, "all");
        graph = $"{graph};[{(takes.Count > 0 ? "all" : "clip")}]{AudioFilters.Tempo(Rate)}[out]";
        var sound = Start(["-loglevel", "error", "-ss", N(s.From), "-i", _file, .. takes.SelectMany(t => new[] { "-i", AudioFilters.TakePath(_file, t.Take) }),
            "-filter_complex", graph, "-map", "[out]", "-t", N(s.Length), "-f", "s16le", "-ar", "48000", "-ac", "2", "pipe:1"], output: true);
        _ = sound.StandardError.ReadToEndAsync(CancellationToken.None);
        return sound;
    }

    private async Task DecodeSoundAsync(RecordingProject p, List<Section> plan, ChannelWriter<byte[]> output, CancellationToken ct)
    {
        Process? current = null, following = null;
        var block = new byte[AudioOutput.BlockFrames * AudioOutput.FrameBytes]; var filled = 0;
        async Task Add(ReadOnlyMemory<byte> data)
        {
            while (data.Length > 0)
            {
                var n = Math.Min(data.Length, block.Length - filled);
                data[..n].CopyTo(block.AsMemory(filled)); filled += n; data = data[n..];
                if (filled == block.Length) { await output.WriteAsync(block, ct); block = new byte[block.Length]; filled = 0; }
            }
        }
        try
        {
            var buffer = new byte[block.Length]; long written = 0;
            for (var n = 0; n < plan.Count; n++)
            {
                var s = plan[n];
                current = following ?? StartSound(p, s); following = null;
                if (n + 1 < plan.Count) following = StartSound(p, plan[n + 1]);
                // Exactly as much sound as picture, padded or trimmed, so that nothing drifts over many cuts.
                var until = (long)Math.Round((s.At + s.Length) * AudioOutput.Rate) * AudioOutput.FrameBytes;
                await using (ct.Register(x => Kill((Process)x!), current))
                {
                    while (written < until)
                    {
                        var want = (int)Math.Min(buffer.Length, until - written);
                        var got = await current.StandardOutput.BaseStream.ReadAtLeastAsync(buffer.AsMemory(0, want), want, false, ct);
                        if (got < want) buffer.AsSpan(got, want - got).Clear();
                        await Add(buffer.AsMemory(0, want)); written += want;
                    }
                }
                End(current); current = null;
            }
            if (filled > 0) await output.WriteAsync(block.AsMemory(0, filled & ~3).ToArray(), ct);
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException or InvalidOperationException) { }
        finally { End(current); End(following); output.TryComplete(); }
    }

    public async ValueTask DisposeAsync()
    {
        _closed.Cancel();
        await _playTask;
        await _seeker;
    }
}

/// <summary>How big playing decodes, for a recording of this size.</summary>
public static class PreviewPlayerSizes
{
    public static (int Width, int Height) Play(int width, int height)
    {
        var h = Math.Max(2, Math.Min(PreviewPlayer.PlayHeight, height) & ~1);
        return (Math.Max(2, (int)Math.Round((double)width * h / height) & ~1), h);
    }
}
