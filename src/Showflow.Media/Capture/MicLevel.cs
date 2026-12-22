using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Showflow.Media.Capture;

/// <summary>
/// How loud a microphone is right now, about twenty times a second, for a level meter and the "no sound" warning.
/// It listens on its own, beside any recording (Windows and PulseAudio/PipeWire both allow that), and keeps nothing.
/// </summary>
public sealed class MicLevel : IDisposable
{
    /// <summary>0 for silence (−60 dB or quieter) to 1 for full scale.</summary>
    public event Action<double>? Changed;
    /// <summary>The loudest level in the last moment, 0–1.</summary>
    public double Current { get; private set; }
    /// <summary>When something louder than a whisper was last heard.</summary>
    public DateTime LastSound { get; private set; } = DateTime.UtcNow;
    /// <summary>The level below which it counts as silence: about −50 dB, quieter than a quiet room through a typical microphone.</summary>
    public const double Silence = 0.17;

    private readonly CancellationTokenSource _stop = new();
    private WasapiCapture? _capture;
    private MMDevice? _device;
    private Process? _ffmpeg;

    public MicLevel(AudioDevice device)
    {
        if (OperatingSystem.IsWindows()) StartWindows(device);
        else StartPulse(device);
    }

    /// <summary>A peak sample value (0–1 of full scale) as a meter position, on a −60 to 0 dB scale.</summary>
    public static double FromPeak(double peak) => peak <= 0.001 ? 0 : Math.Clamp((20 * Math.Log10(peak) + 60) / 60, 0, 1);

    private void Report(double peak)
    {
        Current = FromPeak(peak);
        if (Current > Silence) LastSound = DateTime.UtcNow;
        Changed?.Invoke(Current);
    }

    private void StartWindows(AudioDevice device)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var all = new MMDeviceEnumerator();
        _device = all.GetDevice(device.Id);
        _capture = device.IsSystemAudio ? new WasapiLoopbackCapture(_device) : new WasapiCapture(_device, true, 50);
        var f = _capture.WaveFormat;
        _capture.DataAvailable += (_, e) =>
        {
            double peak = 0;
            if (f.Encoding == WaveFormatEncoding.IeeeFloat || f.Encoding == WaveFormatEncoding.Extensible && f.BitsPerSample == 32)
                for (var i = 0; i + 4 <= e.BytesRecorded; i += 4) peak = Math.Max(peak, Math.Abs(BitConverter.ToSingle(e.Buffer, i)));
            else if (f.BitsPerSample == 16)
                for (var i = 0; i + 2 <= e.BytesRecorded; i += 2) peak = Math.Max(peak, Math.Abs(BitConverter.ToInt16(e.Buffer, i) / 32768.0));
            else if (f.BitsPerSample == 24)
                for (var i = 0; i + 3 <= e.BytesRecorded; i += 3) peak = Math.Max(peak, Math.Abs((e.Buffer[i] << 8 | e.Buffer[i + 1] << 16 | e.Buffer[i + 2] << 24) / 2147483648.0));
            Report(peak);
        };
        _capture.StartRecording();
    }

    private void StartPulse(AudioDevice device)
    {
        // 8 kHz mono is plenty to tell how loud it is.
        _ffmpeg = FFmpeg.Start(["-loglevel", "error", "-f", "pulse", "-name", "Showflow level", "-fragment_size", "1600", "-i", device.Id,
            "-ac", "1", "-ar", "8000", "-f", "s16le", "pipe:1"], output: true);
        var p = _ffmpeg;
        _ = Task.Run(async () =>
        {
            var buffer = new byte[800]; // 50 ms
            try
            {
                var stream = p.StandardOutput.BaseStream;
                while (!_stop.IsCancellationRequested)
                {
                    var n = 0;
                    while (n < buffer.Length) { var r = await stream.ReadAsync(buffer.AsMemory(n), _stop.Token); if (r == 0) return; n += r; }
                    double peak = 0;
                    for (var i = 0; i + 2 <= n; i += 2) peak = Math.Max(peak, Math.Abs(BitConverter.ToInt16(buffer, i) / 32768.0));
                    Report(peak);
                }
            }
            catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException) { }
        });
    }

    public void Dispose()
    {
        _stop.Cancel();
        if (OperatingSystem.IsWindows())
        {
            try { _capture?.StopRecording(); } catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException) { }
            _capture?.Dispose(); _device?.Dispose();
        }
        if (_ffmpeg is { } p) { try { if (!p.HasExited) p.Kill(); } catch (InvalidOperationException) { } p.Dispose(); }
    }
}
