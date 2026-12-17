using Showflow.Core;
using static Showflow.Media.FFmpeg;

namespace Showflow.Media;

public sealed record Thumbnail(TimeSpan Time, byte[] Pixels, int Width, int Height);

public static class MediaAnalysis
{
    public const int PeaksPerSecond = 50;

    /// <summary>Loudest sample (0..1) in each 20 ms of one sound track.</summary>
    public static async Task<float[]> WaveformAsync(string file, int audioStream, CancellationToken ct = default)
    {
        const int rate = 8000, window = rate / PeaksPerSecond;
        using var p = Start(["-loglevel", "error", "-i", file, "-map", $"0:a:{audioStream}", "-af", $"aresample={rate}:async=1:first_pts=0", "-ac", "1", "-f", "s16le", "pipe:1"], output: true);
        await using var _ = ct.Register(() => Kill(p));
        var errors = p.StandardError.ReadToEndAsync(CancellationToken.None);
        var peaks = new List<float>();
        var buffer = new byte[window * 2];
        while (true)
        {
            var got = await p.StandardOutput.BaseStream.ReadAtLeastAsync(buffer, buffer.Length, false, CancellationToken.None);
            if (got < 2) break;
            var max = 0;
            for (var i = 0; i + 1 < got; i += 2) max = Math.Max(max, Math.Abs((int)BitConverter.ToInt16(buffer, i)));
            peaks.Add(max / 32768f);
            if (got < buffer.Length) break;
        }
        await errors;
        ct.ThrowIfCancellationRequested();
        return [.. peaks];
    }

    public static async Task<IReadOnlyList<Thumbnail>> ThumbnailsAsync(RecordingProject project, string file, int count, int height = 48, CancellationToken ct = default)
    {
        var width = Math.Max(2, project.Width * height / Math.Max(1, project.Height) & ~1);
        var list = new List<Thumbnail>();
        for (var i = 0; i < count; i++)
        {
            var t = project.Duration * ((i + 0.5) / count);
            if (await Frames.GrabAsync(file, t, width, height, project.Duration, ct) is { } raw) list.Add(new(t, raw, width, height));
        }
        return list;
    }

    /// <summary>A small picture that stands for the recording in the library, with its markup.</summary>
    public static async Task WriteCoverAsync(RecordingProject p, string file, string destination)
    {
        // Not the very first moment, which is often an empty desktop.
        var first = Timeline.Kept(p).FirstOrDefault() ?? new Clip(TimeSpan.Zero, p.Duration);
        var t = first.Start + first.Length * 0.3;
        int h = Math.Min(540, p.Height) & ~1, w = Math.Max(2, p.Width * h / p.Height & ~1);
        var raw = await Frames.GrabAsync(file, t, w, h, p.Duration) ?? throw new MediaException("No picture.");
        using var source = new SkiaSharp.SKBitmap(new SkiaSharp.SKImageInfo(w, h, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Opaque));
        System.Runtime.InteropServices.Marshal.Copy(raw, 0, source.GetPixels(), raw.Length);
        using var surface = SkiaSharp.SKSurface.Create(source.Info);
        new Compositor(p).Draw(surface.Canvas, source, w, h, t);
        using var image = surface.Snapshot(); using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 85);
        await File.WriteAllBytesAsync(destination, data.ToArray());
    }

    /// <summary>Quiet stretches of a track, trimmed a little so that words are never clipped.</summary>
    public static IReadOnlyList<(TimeSpan From, TimeSpan To)> Silences(float[] peaks, double threshold = 0.02, double minimum = 1.2, double margin = 0.25)
    {
        var result = new List<(TimeSpan, TimeSpan)>();
        var start = -1;
        for (var i = 0; i <= peaks.Length; i++)
        {
            var quiet = i < peaks.Length && peaks[i] < threshold;
            if (quiet) { if (start < 0) start = i; continue; }
            if (start >= 0 && (i - start) / (double)PeaksPerSecond >= minimum)
            {
                var from = start == 0 ? 0 : start / (double)PeaksPerSecond + margin;
                var to = i == peaks.Length ? i / (double)PeaksPerSecond : i / (double)PeaksPerSecond - margin;
                result.Add((TimeSpan.FromSeconds(from), TimeSpan.FromSeconds(to)));
            }
            start = -1;
        }
        return result;
    }
}
