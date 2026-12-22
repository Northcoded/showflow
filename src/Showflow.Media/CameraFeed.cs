using System.Text.RegularExpressions;
using Showflow.Core;
using SkiaSharp;

namespace Showflow.Media;

/// <summary>A webcam that can be recorded.</summary>
public sealed record CameraDevice(string Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary>
/// The webcam is recorded as the recording's second picture, on the same clock as the screen. To keep the two in step
/// when playing and exporting, FFmpeg hands over each frame with the camera picture attached under the screen
/// picture (padded to the same width); <see cref="Picture"/> takes it back out.
/// </summary>
public static partial class CameraFeed
{
    /// <summary>The camera picture's height in decoded frames: enough for the largest bubble in a 1080p video.</summary>
    public const int Height = 360;

    public static bool Has(RecordingProject p) => p.Camera is not null;

    /// <summary>The camera picture's width in decoded frames, never wider than the screen picture.</summary>
    public static int Width(RecordingProject p, int screenWidth) =>
        Math.Max(2, Math.Min(screenWidth & ~1, (int)Math.Round(Height * (p.Camera?.Aspect ?? 16 / 9.0)) & ~1));

    public static int FrameBytes(RecordingProject p, int width, int height) => width * (height + (Has(p) ? Height : 0)) * 4;

    /// <summary>
    /// FFmpeg arguments that read the screen picture at width × height, and the camera under it when there is one,
    /// both through the same <paramref name="timing"/> filters (speed, frame rate) so they stay in step.
    /// </summary>
    public static List<string> PictureArgs(RecordingProject p, string timing, int width, int height)
    {
        var t = timing.Length == 0 ? "" : timing + ",";
        if (!Has(p)) return ["-map", "0:v:0", "-vf", $"{t}scale={width}:{height}:flags=bicubic"];
        var cw = Width(p, width);
        return ["-filter_complex",
            $"[0:v:0]{t}scale={width}:{height}:flags=bicubic,format=bgra[s];" +
            $"[0:v:1]{t}scale={cw}:{Height}:flags=bicubic,format=bgra,pad={width}:{Height}:0:0:black[c];[s][c]vstack=inputs=2"];
    }

    /// <summary>The camera picture from a frame read with <see cref="PictureArgs"/>; null when there's none.</summary>
    public static SKBitmap? Picture(RecordingProject p, byte[] frame, int width, int height)
    {
        if (!Has(p) || frame.Length < FrameBytes(p, width, height)) return null;
        var cw = Width(p, width);
        var bitmap = new SKBitmap(new SKImageInfo(cw, Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        var pixels = bitmap.GetPixels(); var row = width * 4; var start = width * height * 4;
        for (var y = 0; y < Height; y++) System.Runtime.InteropServices.Marshal.Copy(frame, start + y * row, pixels + y * cw * 4, cw * 4);
        return bitmap;
    }

    // ---------------- Finding cameras ----------------

    public static async Task<IReadOnlyList<CameraDevice>> ListAsync()
    {
        // For trying the camera features on machines without one (tests, screenshots).
        if (Environment.GetEnvironmentVariable("SHOWFLOW_TEST_CAMERA") == "1") return [new CameraDevice("test:", "Test camera")];
        try
        {
            if (OperatingSystem.IsWindows()) return ParseDirectShow(await FFmpeg.DescribeAsync("-hide_banner", "-list_devices", "true", "-f", "dshow", "-i", "dummy"));
            if (OperatingSystem.IsLinux()) return LinuxCameras();
        }
        catch (Exception e) when (e is MediaException or IOException or UnauthorizedAccessException) { }
        return [];
    }

    /// <summary>The video devices in FFmpeg's DirectShow list.</summary>
    public static IReadOnlyList<CameraDevice> ParseDirectShow(string text) =>
        DirectShowRegex().Matches(text).Select(m => new CameraDevice("video=" + m.Groups[1].Value, m.Groups[1].Value)).DistinctBy(c => c.Id).ToList();
    [GeneratedRegex(@"""([^""]+)""\s*\(video\)")] private static partial Regex DirectShowRegex();

    /// <summary>Webcams on Linux: each /dev/videoN whose first interface captures pictures (index 0).</summary>
    private static IReadOnlyList<CameraDevice> LinuxCameras()
    {
        var found = new List<CameraDevice>();
        var sys = "/sys/class/video4linux";
        if (!Directory.Exists(sys)) return found;
        foreach (var dir in Directory.GetDirectories(sys).Order(StringComparer.Ordinal))
        {
            var index = File.Exists(Path.Combine(dir, "index")) ? File.ReadAllText(Path.Combine(dir, "index")).Trim() : "0";
            if (index != "0") continue; // the same camera's metadata interface
            var name = File.Exists(Path.Combine(dir, "name")) ? File.ReadAllText(Path.Combine(dir, "name")).Trim() : Path.GetFileName(dir);
            found.Add(new CameraDevice("/dev/" + Path.GetFileName(dir), name));
        }
        return found;
    }

    /// <summary>FFmpeg input arguments for a camera. "test:" ids are a moving test picture, for the self-test.</summary>
    public static string[] InputArguments(CameraDevice c) =>
        c.Id.StartsWith("test:", StringComparison.Ordinal)
            ? ["-re", "-f", "lavfi", "-i", "testsrc2=s=640x480:r=30"]
            : OperatingSystem.IsWindows()
                ? ["-use_wallclock_as_timestamps", "1", "-thread_queue_size", "64", "-rtbufsize", "256M", "-f", "dshow", "-i", c.Id]
                : ["-use_wallclock_as_timestamps", "1", "-thread_queue_size", "64", "-f", "v4l2", "-i", c.Id];

    // ---------------- Drawing the bubble ----------------

    /// <summary>Where the bubble goes in a picture box (pixels), and whether it shows at this moment.</summary>
    public static SKRect? Place(RecordingProject p, double boxX, double boxY, double boxW, double boxH, TimeSpan t)
    {
        if (p.Camera is not { Show: true } c) return null;
        var size = c.Size;
        if (p.Events.OfType<CameraEvent>().LastOrDefault(e => e.IsActiveAt(t)) is { } stretch)
        {
            if (stretch.Hidden) return null;
            size = stretch.Size;
        }
        var d = (float)(CameraStyle.HeightOf(size) * boxH);
        var margin = (float)(0.035 * boxH);
        float cx, cy;
        if (c.X is { } x && c.Y is { } y) { cx = (float)(boxX + x * boxW); cy = (float)(boxY + y * boxH); }
        else
        {
            var right = c.Corner is Corner.BottomRight or Corner.TopRight; var bottom = c.Corner is Corner.BottomRight or Corner.BottomLeft;
            cx = (float)(right ? boxX + boxW - margin - d / 2 : boxX + margin + d / 2);
            cy = (float)(bottom ? boxY + boxH - margin - d / 2 : boxY + margin + d / 2);
        }
        cx = Math.Clamp(cx, (float)boxX + d / 2, (float)(boxX + boxW) - d / 2); cy = Math.Clamp(cy, (float)boxY + d / 2, (float)(boxY + boxH) - d / 2);
        return SKRect.Create(cx - d / 2, cy - d / 2, d, d);
    }

    /// <summary>The camera picture as a circle or a rounded square, cropped to its middle, with a thin light edge and a soft shadow.</summary>
    public static void Draw(SKCanvas canvas, RecordingProject p, SKBitmap camera, SKRect at)
    {
        var round = p.Camera?.Shape == CameraShape.Rounded ? at.Width * 0.22f : at.Width / 2;
        using (var shadow = new SKPaint { IsAntialias = true, Color = SKColors.Black.WithAlpha(90), MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, at.Width * 0.05f) })
            canvas.DrawRoundRect(SKRect.Create(at.Left, at.Top + at.Width * 0.03f, at.Width, at.Height), round, round, shadow);
        // The middle square of the camera picture.
        var side = Math.Min(camera.Width, camera.Height);
        var source = SKRect.Create((camera.Width - side) / 2f, (camera.Height - side) / 2f, side, side);
        canvas.Save();
        canvas.ClipRoundRect(new SKRoundRect(at, round), antialias: true);
        using (var paint = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true }) canvas.DrawBitmap(camera, source, at, paint);
        canvas.Restore();
        using var edge = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = Math.Max(1.5f, at.Width * 0.012f), Color = SKColors.White.WithAlpha(200) };
        canvas.DrawRoundRect(at, round, round, edge);
    }
}
