using System.Diagnostics;
using Showflow.Core;

namespace Showflow.Media.Capture;

/// <summary>Records one spoken sentence from a microphone.</summary>
public sealed class VoiceRecorder : IDisposable
{
    private readonly string _file;
    private readonly Process _ffmpeg;
    private readonly Task<string> _log;
    private readonly IDisposable? _device;

    private VoiceRecorder(AudioDevice microphone, string file)
    {
        _file = file;
        string[] input;
        if (OperatingSystem.IsWindows())
        {
            WindowsAudio a;
            try { a = new WindowsAudio(microphone); _device = a; a.Start(); }
            catch (Exception e) when (e is not MediaException) { _device?.Dispose(); throw new MediaException($"“{microphone.Name}” could not be opened: {e.Message}"); }
            input = a.InputArguments;
        }
        else input = ["-f", "pulse", "-name", "Showflow", "-sample_rate", "48000", "-channels", "1", "-fragment_size", "3840", "-i", microphone.Id];
        try { _ffmpeg = FFmpeg.Start(["-loglevel", "error", "-y", .. input, "-af", "asetpts=N/SR/TB", "-ac", "1", "-ar", "48000", "-c:a", "pcm_s16le", "-flush_packets", "1", "-f", "wav", file], input: true); }
        catch { _device?.Dispose(); throw; }
        _log = _ffmpeg.StandardError.ReadToEndAsync();
    }

    /// <summary>Returns once sound is really arriving, so that the first word is not lost.</summary>
    public static async Task<VoiceRecorder> StartAsync(AudioDevice microphone, string file, CancellationToken ct = default)
    {
        var r = new VoiceRecorder(microphone, file);
        try
        {
            for (var wait = Stopwatch.StartNew(); !File.Exists(file) || new FileInfo(file).Length < 4000; await Task.Delay(20, ct))
            {
                if (r._ffmpeg.HasExited) throw new MediaException("The microphone could not be recorded. " + FFmpeg.Summary(await r._log));
                if (wait.Elapsed > TimeSpan.FromSeconds(6)) throw new MediaException("No sound arrived from the microphone.");
            }
            return r;
        }
        catch { r.Dispose(); throw; }
    }

    /// <summary>Loudness of the last tenth of a second, 0 to 1.</summary>
    public float Level
    {
        get
        {
            try
            {
                using var f = new FileStream(_file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var buffer = new byte[9600];
                if (f.Length < buffer.Length + 200) return 0;
                f.Position = (f.Length - buffer.Length) & ~1L;
                var n = f.ReadAtLeast(buffer, buffer.Length, false); var max = 0;
                for (var i = 0; i + 1 < n; i += 2) max = Math.Max(max, Math.Abs((int)BitConverter.ToInt16(buffer, i)));
                return max / 32768f;
            }
            catch (IOException) { return 0; }
        }
    }

    /// <summary>Stops, trims the silence at both ends, and returns the length of what is left.</summary>
    public async Task<TimeSpan> StopAsync()
    {
        try { await _ffmpeg.StandardInput.WriteAsync('q'); await _ffmpeg.StandardInput.FlushAsync(); } catch (IOException) { }
        using (var limit = new CancellationTokenSource(5000))
            try { await _ffmpeg.WaitForExitAsync(limit.Token); } catch (OperationCanceledException) { FFmpeg.Kill(_ffmpeg); }
        Dispose();
        return await TrimAsync(_file);
    }

    public static async Task<TimeSpan> TrimAsync(string file)
    {
        var peaks = await MediaAnalysis.WaveformAsync(file, 0);
        var max = peaks.DefaultIfEmpty().Max();
        if (max < 0.01) throw new MediaException("Nothing was heard. Check the microphone and try again.");
        var loud = Math.Max(0.008f, max * 0.06f);
        const double step = 1.0 / MediaAnalysis.PeaksPerSecond;
        var from = Math.Max(0, Array.FindIndex(peaks, p => p >= loud) * step - 0.08);
        var to = Math.Min(peaks.Length * step, (Array.FindLastIndex(peaks, p => p >= loud) + 1) * step + 0.18);
        var trimmed = file + ".trim.wav";
        await FFmpeg.RunAsync(["-y", "-ss", FFmpeg.N(from), "-i", file, "-t", FFmpeg.N(to - from), "-af", "afade=t=in:d=0.01", "-c:a", "pcm_s16le", trimmed]);
        File.Move(trimmed, file, overwrite: true);
        return TimeSpan.FromSeconds(to - from);
    }

    /// <summary>How much to turn a take up or down so that it is as loud as the sentence it replaces.</summary>
    public static async Task<double> MatchVolumeAsync(string take, float[] original, TimeSpan from, TimeSpan to)
    {
        static double Loud(IEnumerable<float> peaks) { var all = peaks.OrderDescending().ToList(); return all.Count == 0 ? 0 : all.Take(Math.Max(1, all.Count / 3)).Average(); }
        int a = (int)(from.TotalSeconds * MediaAnalysis.PeaksPerSecond), b = (int)(to.TotalSeconds * MediaAnalysis.PeaksPerSecond);
        double old = Loud(original.Skip(a).Take(b - a)), now = Loud(await MediaAnalysis.WaveformAsync(take, 0));
        return old < 0.01 || now < 0.001 ? 1 : Math.Clamp(old / now, 0.25, 4);
    }

    public void Dispose()
    {
        FFmpeg.Kill(_ffmpeg);
        _device?.Dispose();
    }
}
