using System.Text.Json;
using Showflow.Core;
using SkiaSharp;

namespace Showflow.Media;

/// <summary>A line of text that was on screen from Start to End, in the same place (0–1 of the picture).</summary>
public sealed record ScreenLine(string Text, double X, double Y, double Width, double Height, TimeSpan Start, TimeSpan End);

/// <summary>
/// Everything readable on screen through a recording, so it can be searched. Read once a second on this computer and
/// kept in a small file beside the recording; the recording itself is never changed.
/// </summary>
public static class ScreenIndex
{
    public const string FileName = "screen-text.json";
    private sealed record Saved(long Length, DateTime Written, double Every, List<ScreenLine> Lines);

    private static string PathFor(string recording) => Path.Combine(Path.GetDirectoryName(recording) ?? ".", FileName);

    /// <summary>The saved index, if it belongs to this recording as it is now.</summary>
    public static List<ScreenLine>? Load(string recording)
    {
        try
        {
            var path = PathFor(recording);
            if (!File.Exists(path) || !File.Exists(recording)) return null;
            var saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(path));
            var info = new FileInfo(recording);
            return saved is not null && saved.Length == info.Length && saved.Written == info.LastWriteTimeUtc ? saved.Lines : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    public static async Task<List<ScreenLine>> BuildAsync(string recording, RecordingProject p, IProgress<double>? progress = null, CancellationToken ct = default, double every = 1.0)
    {
        if (!TextFinder.IsReady) throw new MediaException("The text model isn’t downloaded yet.");
        var open = new List<(ScreenLine Line, string Key, TimeSpan Last)>();
        var done = new List<ScreenLine>();
        using var reader = new ScreenTextReader();
        byte[]? lastLook = null; List<FoundText> lastLines = [];
        var count = Math.Max(1, (int)Math.Ceiling(p.Duration.TotalSeconds / every));
        for (var n = 0; n < count; n++)
        {
            ct.ThrowIfCancellationRequested();
            var t = TimeSpan.FromSeconds(n * every);
            var raw = await Frames.GrabAsync(recording, t, p.Width, p.Height, p.Duration, ct);
            if (raw is null) { progress?.Report((n + 1.0) / count); continue; }
            var look = PrivateText.Thumbnail(raw, p.Width, p.Height);
            if (lastLook is null || PrivateText.Changed(look, lastLook))
                lastLines = await Task.Run(() =>
                {
                    using var bitmap = new SKBitmap(new SKImageInfo(p.Width, p.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
                    System.Runtime.InteropServices.Marshal.Copy(raw, 0, bitmap.GetPixels(), Math.Min(raw.Length, bitmap.ByteCount));
                    return reader.Read(bitmap);
                }, ct);
            lastLook = look;
            var seen = new HashSet<int>();
            foreach (var f in lastLines)
            {
                var key = Key(f.Text);
                if (key.Length < 2 || f.Score < 0.6) continue;
                var b = f.Box;
                var line = new ScreenLine(f.Text, (double)b.Left / p.Width, (double)b.Top / p.Height, (double)b.Width / p.Width, (double)b.Height / p.Height, t, t + TimeSpan.FromSeconds(every));
                var same = open.FindIndex(o => o.Key == key && Math.Abs(o.Line.X - line.X) < 0.01 && Math.Abs(o.Line.Y - line.Y) < 0.01);
                if (same >= 0) { open[same] = (open[same].Line with { End = line.End }, key, t); seen.Add(same); }
                else { open.Add((line, key, t)); seen.Add(open.Count - 1); }
            }
            // Lines that weren't on screen this time are finished.
            for (var i = open.Count - 1; i >= 0; i--)
                if (!seen.Contains(i)) { done.Add(open[i].Line); open.RemoveAt(i); }
            progress?.Report((n + 1.0) / count);
        }
        done.AddRange(open.Select(o => o.Line));
        var lines = done.Select(l => l with { End = l.End > p.Duration ? p.Duration : l.End }).OrderBy(l => l.Start).ThenBy(l => l.Y).ThenBy(l => l.X).ToList();
        try
        {
            var info = new FileInfo(recording);
            await File.WriteAllTextAsync(PathFor(recording), JsonSerializer.Serialize(new Saved(info.Length, info.LastWriteTimeUtc, every, lines)), ct);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // searching still works this time
        return lines;
    }

    /// <summary>Letters and digits only, lower case: the reader sometimes misses or adds spaces.</summary>
    public static string Key(string text) => new string(text.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    /// <summary>Lines whose text holds the words searched for, ignoring case, spaces and punctuation.</summary>
    public static IEnumerable<ScreenLine> Search(IEnumerable<ScreenLine> lines, string words)
    {
        var key = Key(words);
        return key.Length == 0 ? [] : lines.Where(l => Key(l.Text).Contains(key, StringComparison.Ordinal));
    }
}
