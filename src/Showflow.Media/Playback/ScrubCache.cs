using System.Runtime.InteropServices;
using SkiaSharp;
using static Showflow.Media.FFmpeg;

namespace Showflow.Media.Playback;

/// <summary>
/// Ten small JPEG pictures per second of recording, in one file next to it. Finding an exact frame takes FFmpeg a
/// tenth of a second or more; one of these is on screen in a few milliseconds, which is what makes dragging feel direct.
/// It is made once, in the background, and can be deleted at any time.
/// </summary>
public sealed class ScrubCache
{
    private const double PerSecond = 10;
    public const string FileName = "scrub.cache";
    private readonly string _file;
    private readonly List<(long Start, int Length)> _index;
    private ScrubCache(string file, List<(long, int)> index) { _file = file; _index = index; }
    public int Count => _index.Count;

    public static async Task<ScrubCache> OpenAsync(string recording, CancellationToken ct)
    {
        var file = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(recording))!, FileName);
        if (!File.Exists(file))
        {
            var part = $"{file}.{Guid.NewGuid():N}.part";
            try
            {
                using var p = Start(["-loglevel", "error", "-y", "-threads", "2", "-i", recording, "-map", "0:v:0", "-vf", $"fps={N(PerSecond)}:start_time=0,scale=-2:'min(360,ih)'", "-c:v", "mjpeg", "-q:v", "6", "-f", "mjpeg", part]);
                try { p.PriorityClass = System.Diagnostics.ProcessPriorityClass.BelowNormal; } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                await using var kill = ct.Register(() => Kill(p));
                var errors = p.StandardError.ReadToEndAsync(CancellationToken.None);
                await p.WaitForExitAsync(CancellationToken.None);
                ct.ThrowIfCancellationRequested();
                if (p.ExitCode != 0) throw new MediaException(Summary(await errors));
                File.Move(part, file, overwrite: true);
            }
            finally { try { File.Delete(part); } catch (IOException) { } }
        }
        return new(file, await Task.Run(() => Index(file), ct));
    }

    /// <summary>Pictures begin with FF D8 and end with FF D9; inside one, FF is always followed by something else.</summary>
    internal static List<(long, int)> Index(string file)
    {
        var index = new List<(long, int)>(); long start = -1, at = 0; var previous = -1;
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
        var buffer = new byte[1 << 20];
        for (int n; (n = stream.Read(buffer)) > 0; at += n)
            for (var i = 0; i < n; i++)
            {
                var b = buffer[i];
                if (previous == 0xFF)
                {
                    if (b == 0xD8 && start < 0) start = at + i - 1;
                    else if (b == 0xD9 && start >= 0) { index.Add((start, (int)(at + i + 1 - start))); start = -1; }
                }
                previous = b;
            }
        return index;
    }

    public PreviewFrame? Nearest(TimeSpan t)
    {
        if (_index.Count == 0) return null;
        var (start, length) = _index[Math.Clamp((int)(t.TotalSeconds * PerSecond), 0, _index.Count - 1)];
        try
        {
            var data = new byte[length];
            using (var f = new FileStream(_file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) { f.Position = start; f.ReadExactly(data); }
            var size = SKBitmap.DecodeBounds(data);
            using var picture = SKBitmap.Decode(data, new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
            if (picture is null) return null;
            var raw = new byte[picture.Width * picture.Height * 4];
            for (var y = 0; y < picture.Height; y++) Marshal.Copy(picture.GetPixels() + y * picture.RowBytes, raw, y * picture.Width * 4, picture.Width * 4);
            return new PreviewFrame(raw, picture.Width, picture.Height, t);
        }
        catch (Exception e) when (e is IOException or EndOfStreamException or UnauthorizedAccessException) { return null; }
    }
}
