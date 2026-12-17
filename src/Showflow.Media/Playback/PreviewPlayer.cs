using System.Diagnostics;
using System.Threading.Channels;
using Showflow.Core;
using static Showflow.Media.FFmpeg;

namespace Showflow.Media.Playback;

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

    public PreviewPlayer(RecordingProject project, string file, int maxHeight = 720)
    {
        (_project, _file) = (project, file);
        _fps = Math.Min(30, project.FrameRate > 0 ? project.FrameRate : 30);
        _height = Math.Min(maxHeight, project.Height) & ~1;
        _width = Math.Max(2, (int)Math.Round((double)project.Width * _height / project.Height) & ~1);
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

    public void ShowCurrent()
    {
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
                if (await Frames.GrabAsync(_file, t, _width, _height, _project.Duration, _closed.Token) is { } raw && !IsPlaying)
                    FrameReady?.Invoke(new(raw, _width, _height, t));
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

    private async Task RunAsync(RecordingProject p, CancellationToken ct)
    {
        foreach (var clip in Timeline.Kept(p).ToList())
        {
            if (clip.End <= Position + FrameLength) continue;
            await PlaySectionAsync(p, Position > clip.Start ? Position : clip.Start, clip.End, clip.Speed, Rate, ct);
        }
    }

    private async Task PlaySectionAsync(RecordingProject p, TimeSpan from, TimeSpan to, double clipSpeed, double rate, CancellationToken outer)
    {
        var speed = clipSpeed * rate;
        using var local = CancellationTokenSource.CreateLinkedTokenSource(outer);
        var ct = local.Token;
        var outFps = Math.Min(_fps, 30);
        var length = (to - from) / speed;
        using var video = Start(["-loglevel", "error", "-ss", N(from), "-i", _file, "-map", "0:v:0", "-an",
            "-vf", $"setpts=PTS/{N(speed)},fps={N(outFps)}:start_time=0,tpad=stop=-1:stop_mode=clone,scale={_width}:{_height}:flags=bilinear",
            "-t", N(length), "-f", "rawvideo", "-pix_fmt", "bgra", "pipe:1"], output: true);
        _ = video.StandardError.ReadToEndAsync(CancellationToken.None);
        // New takes play at natural speed whatever the picture does, so they are added after the clip's own speed.
        var start = Timeline.ToOutput(p, from); var end = start + (to - from) / clipSpeed;
        var takes = AudioFilters.Takes(p, _file).Where(t => t.At < end && t.At + t.Take.TakeLength > start).ToList();
        var mix = AudioFilters.Mix(p, 0, "mix", from);
        string Graph()
        {
            var g = $"{mix ?? "anullsrc=r=48000:cl=stereo[mix]"};[mix]{AudioFilters.Tempo(clipSpeed)}[clip]";
            if (takes.Count > 0) g += ";" + AudioFilters.Overlay(takes, "clip", 1, start, "all");
            return $"{g};[{(takes.Count > 0 ? "all" : "clip")}]{AudioFilters.Tempo(rate)}[out]";
        }
        using var sound = mix is not null || takes.Count > 0
            ? Start(["-loglevel", "error", "-ss", N(from), "-i", _file, .. takes.SelectMany(t => new[] { "-i", AudioFilters.TakePath(_file, t.Take) }),
                "-filter_complex", Graph(), "-map", "[out]", "-t", N(length), "-f", "s16le", "-ar", "48000", "-ac", "2", "pipe:1"], output: true)
            : null;
        if (sound is not null) _ = sound.StandardError.ReadToEndAsync(CancellationToken.None);
        await using var k1 = ct.Register(() => { Kill(video); if (sound is not null) Kill(sound); });

        var frames = Channel.CreateBounded<PreviewFrame>(12);
        var reader = Task.Run(async () =>
        {
            try
            {
                for (var i = 0; ; i++)
                {
                    var raw = new byte[_width * _height * 4];
                    if (!await ReadFrameAsync(video.StandardOutput.BaseStream, raw, ct)) break;
                    await frames.Writer.WriteAsync(new(raw, _width, _height, from + TimeSpan.FromSeconds(i * speed / outFps)), ct);
                }
            }
            catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException) { }
            finally { frames.Writer.TryComplete(); }
        }, CancellationToken.None);

        AudioOutput? output = null;
        try
        {
            if (!await frames.Reader.WaitToReadAsync(ct)) return;
            if (sound is not null) { output = AudioOutput.TryOpen(); HasSound = output is not null; }
            var block = new byte[AudioOutput.BlockFrames * AudioOutput.FrameBytes];
            var soundEnded = output is null;
            Task<int>? pending = null;
            var clock = new Stopwatch();
            double soundBase = 0; // clock offset once sound has run out before the picture
            PreviewFrame? next = null;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                while (!soundEnded && output!.CanQueue)
                {
                    pending ??= sound!.StandardOutput.BaseStream.ReadAtLeastAsync(block, block.Length, false, ct).AsTask();
                    if (!pending.IsCompleted && output.QueuedBlocks > 1) break;
                    var got = await pending; pending = null;
                    if (got > 0) output.Queue(block.AsSpan(0, got & ~3));
                    if (got < block.Length) soundEnded = true;
                }
                double now;
                if (output is not null && (!soundEnded || output.QueuedBlocks > 0)) { output.Play(); now = soundBase = output.PlayedSeconds; }
                else { if (!clock.IsRunning) clock.Start(); now = soundBase + clock.Elapsed.TotalSeconds; }
                var time = from + TimeSpan.FromSeconds(now * speed);

                PreviewFrame? show = null;
                while (true)
                {
                    if (next is null && !frames.Reader.TryRead(out next)) break;
                    if (next.Time > time) break;
                    show = next; next = null;
                }
                if (show is not null) { Position = show.Time; FrameReady?.Invoke(show); }
                if (time >= to || next is null && frames.Reader.Completion.IsCompleted) break;
                await Task.Delay(5, ct);
            }
            Position = to;
        }
        finally { local.Cancel(); output?.Dispose(); await reader; }
    }

    public async ValueTask DisposeAsync()
    {
        _closed.Cancel();
        await _playTask;
        await _seeker;
    }
}
