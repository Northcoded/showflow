using System.IO.Pipes;
using System.Runtime.Versioning;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Showflow.Media.Capture;

/// <summary>Records a microphone, or what the computer is playing, through WASAPI and hands it to FFmpeg over a named pipe.</summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsAudio : IDisposable
{
    private readonly WasapiCapture _capture;
    private readonly MMDevice _device;
    private readonly NamedPipeServerStream _pipe;
    private readonly Queue<byte[]> _pending = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly string _name = "showflow-" + Guid.NewGuid().ToString("N");
    private Task _pump = Task.CompletedTask;

    public static IReadOnlyList<AudioDevice> Devices()
    {
        var found = new List<AudioDevice>();
        using var all = new MMDeviceEnumerator();
        foreach (var (flow, system) in new[] { (DataFlow.Capture, false), (DataFlow.Render, true) })
        {
            string? preferred = null;
            if (all.HasDefaultAudioEndpoint(flow, Role.Console)) using (var d = all.GetDefaultAudioEndpoint(flow, Role.Console)) preferred = d.ID;
            foreach (var d in all.EnumerateAudioEndPoints(flow, DeviceState.Active)) using (d) found.Add(new(d.ID, d.FriendlyName, d.ID == preferred, system));
        }
        return found;
    }

    public WindowsAudio(AudioDevice device)
    {
        using var all = new MMDeviceEnumerator();
        _device = all.GetDevice(device.Id);
        _capture = device.IsSystemAudio ? new WasapiLoopbackCapture(_device) : new WasapiCapture(_device, true, 20);
        _pipe = new NamedPipeServerStream(_name, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 1 << 18);
    }

    public string[] InputArguments
    {
        get
        {
            var f = _capture.WaveFormat;
            var format = f.BitsPerSample switch { 32 when f.Encoding != WaveFormatEncoding.Pcm => "f32le", 32 => "s32le", 24 => "s24le", _ => "s16le" };
            return ["-use_wallclock_as_timestamps", "1", "-thread_queue_size", "1024", "-f", format, "-sample_rate", $"{f.SampleRate}", "-ch_layout", f.Channels switch { 1 => "mono", 2 => "stereo", 6 => "5.1", 8 => "7.1", _ => $"{f.Channels}c" }, "-i", @"\\.\pipe\" + _name];
        }
    }

    public void Start()
    {
        _capture.DataAvailable += (_, e) =>
        {
            if (e.BytesRecorded == 0) return;
            lock (_pending) { _pending.Enqueue(e.Buffer.AsSpan(0, e.BytesRecorded).ToArray()); if (_pending.Count > 500) _pending.Dequeue(); }
        };
        _pump = Task.Run(PumpAsync);
        _capture.StartRecording();
    }

    private async Task PumpAsync()
    {
        try
        {
            await _pipe.WaitForConnectionAsync(_stop.Token);
            lock (_pending) _pending.Clear();
            var f = _capture.WaveFormat;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            long written = 0;
            while (!_stop.IsCancellationRequested)
            {
                byte[]? next;
                lock (_pending) _pending.TryDequeue(out next);
                if (next is null)
                {
                    // Windows sends nothing at all while the computer is silent, so silence has to be filled in.
                    var behind = (long)(clock.Elapsed.TotalSeconds * f.SampleRate) * f.BlockAlign - written;
                    if (behind > f.AverageBytesPerSecond / 5) next = new byte[behind - f.AverageBytesPerSecond / 10 / f.BlockAlign * f.BlockAlign];
                    else { await Task.Delay(5, _stop.Token); continue; }
                }
                await _pipe.WriteAsync(next, _stop.Token);
                written += next.Length;
            }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException) { }
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _capture.StopRecording(); } catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException) { }
        try { _pump.Wait(1000); } catch (AggregateException) { }
        _pipe.Dispose(); _capture.Dispose(); _device.Dispose();
    }
}
