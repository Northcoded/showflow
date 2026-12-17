using System.Diagnostics;
using System.IO.Pipes;

namespace Showflow.Media.Capture;

/// <summary>
/// Turns a source that only delivers a frame when something changes into a steady one, by repeating the newest
/// frame. Windows Graphics Capture works that way: without this, a still screen would delay the start of a
/// recording and cut off its end.
/// </summary>
internal sealed class FramePump : IDisposable
{
    private readonly Process _process;
    private readonly int _fps;
    private readonly string _name = "showflow-" + Guid.NewGuid().ToString("N");
    private readonly NamedPipeServerStream _pipe;
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource<(int, int)> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object _lock = new();
    private byte[] _latest = [];
    private Task _writer = Task.CompletedTask;
    private readonly Task _reader;
    /// <summary>Set when the source ended by itself, for example because the window was closed.</summary>
    public string? Closed { get; private set; }
    public string Url => OperatingSystem.IsWindows() ? @"\\.\pipe\" + _name : "unix:" + Path.Combine(Path.GetTempPath(), "CoreFxPipe_" + _name);

    /// <param name="source">An FFmpeg lavfi source.</param>
    public FramePump(string source, int fps)
    {
        _fps = fps;
        _pipe = new NamedPipeServerStream(_name, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 1 << 20);
        try
        {
            _process = FFmpeg.Start(["-loglevel", "info", "-nostats", "-f", "lavfi", "-i", source, "-vf", "crop=trunc(iw/2)*2:trunc(ih/2)*2:0:0",
                "-fps_mode", "passthrough", "-f", "rawvideo", "-pix_fmt", "bgra", "pipe:1"], output: true);
        }
        catch { _pipe.Dispose(); throw; }
        _reader = Task.Run(ReadAsync);
    }

    private async Task ReadAsync()
    {
        var log = new List<string>();
        try
        {
            MediaInfo? info = null;
            var output = false;
            while (info is null && await _process.StandardError.ReadLineAsync() is { } line)
            {
                log.Add(line);
                output |= line.StartsWith("Output #", StringComparison.Ordinal);
                if (output && line.Contains("Video:") && FFmpeg.ParseInfo(line) is { HasVideo: true } found) info = found;
            }
            if (info is null) throw new MediaException(FFmpeg.Summary(string.Join('\n', log)));
            _ = _process.StandardError.ReadToEndAsync();
            var (next, spare) = (new byte[info.Width * info.Height * 4], new byte[info.Width * info.Height * 4]);
            while (await FFmpeg.ReadFrameAsync(_process.StandardOutput.BaseStream, next, _stop.Token))
            {
                lock (_lock) { (_latest, next) = (next, _latest.Length > 0 ? _latest : spare); }
                _ready.TrySetResult((info.Width, info.Height));
            }
            throw new MediaException("The screen or window can no longer be recorded. It may have been closed.");
        }
        catch (Exception e) when (e is MediaException or IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
        {
            if (!_stop.IsCancellationRequested) Closed = e.Message;
            _ready.TrySetException(new MediaException(e.Message));
        }
    }

    public async Task<(int Width, int Height)> ReadyAsync(CancellationToken ct)
    {
        (int, int) size;
        try { size = await _ready.Task.WaitAsync(TimeSpan.FromSeconds(6), ct); }
        catch (TimeoutException) { throw new MediaException("No picture arrived."); }
        _writer = Task.Run(WriteAsync, CancellationToken.None);
        return size;
    }

    private async Task WriteAsync()
    {
        try
        {
            await _pipe.WaitForConnectionAsync(_stop.Token);
            var copy = new byte[_latest.Length];
            var clock = Stopwatch.StartNew();
            for (long n = 1; !_stop.IsCancellationRequested; n++)
            {
                lock (_lock) _latest.CopyTo(copy, 0);
                await _pipe.WriteAsync(copy, _stop.Token);
                var wait = TimeSpan.FromSeconds((double)n / _fps) - clock.Elapsed;
                if (wait > TimeSpan.Zero) await Task.Delay(wait, _stop.Token);
                else n = (long)(clock.Elapsed.TotalSeconds * _fps); // too slow for a moment: skip, FFmpeg stamps frames on arrival
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { }
    }

    public void Dispose()
    {
        _stop.Cancel();
        FFmpeg.Kill(_process);
        _pipe.Dispose();
        try { Task.WaitAll([_reader, _writer], 2000); } catch (AggregateException) { }
        _process.Dispose();
    }
}
