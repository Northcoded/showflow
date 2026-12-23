using Showflow.Core;
using Showflow.Media;
using Showflow.Media.Capture;
using SkiaSharp;
using Xunit;

namespace Showflow.Tests;

public class MediaTests
{
    private static TimeSpan S(double s) => TimeSpan.FromSeconds(s);

    [Fact]
    public void ReadsWhatFFmpegSaysAboutAFile()
    {
        var info = FFmpeg.ParseInfo("""
            Input #0, matroska,webm, from 'recording.mkv':
              Duration: 00:01:05.50, start: 0.000000, bitrate: 1567 kb/s
              Stream #0:0: Video: h264 (High), yuv420p(tv, bt709, progressive), 2560x1440 [SAR 1:1 DAR 16:9], 30 fps, 30 tbr, 1k tbn (default)
              Stream #0:1: Audio: pcm_s16le, 48000 Hz, 1 channels, s16, 768 kb/s (default)
                Metadata:
                  title           : Microphone
              Stream #0:2: Audio: pcm_s16le, 48000 Hz, 2 channels, s16, 1536 kb/s
                Metadata:
                  title           : System audio
            """.Replace("\r", ""));
        Assert.Equal((S(65.5), 2560, 1440, 30d), (info.Duration, info.Width, info.Height, info.FrameRate));
        Assert.Equal(["Microphone", "System audio"], info.Audio.Select(a => a.Title));
    }

    [Fact]
    public void SidewaysPhoneVideosSwapWidthAndHeight()
    {
        var info = FFmpeg.ParseInfo("  Duration: 00:00:05.00, start: 0\n  Stream #0:0(und): Video: hevc (Main), yuv420p, 1920x1080, 30 fps\n    Side data:\n      displaymatrix: rotation of -90.00 degrees\n");
        Assert.Equal((1080, 1920), (info.Width, info.Height));
    }

    [Fact]
    public void TellsMicrophonesFromComputerSound()
    {
        var found = CaptureSources.ParsePulse("Auto-detected sources for pulse:\n  alsa_output.usb.monitor [Monitor of USB Headset] (none)\n* alsa_input.usb-Blue [Yeti [2]] (audio)\n");
        Assert.Equal("@DEFAULT_MONITOR@", found[0].Id);
        Assert.Contains(found, d => d is { Id: "alsa_input.usb-Blue", Name: "Yeti [2]", IsDefault: true, IsSystemAudio: false });
        Assert.Contains(found, d => d is { Name: "USB Headset", IsSystemAudio: true });
    }

    [Fact]
    public void ChaptersFollowTheCutsAndAreEscaped()
    {
        var p = new RecordingProject { Title = "A=B", Duration = S(10), Events = [new MarkerEvent { Start = S(6), Label = "Save; done" }, new MarkerEvent { Start = S(3), Label = "cut away" }] };
        p = Timeline.RemoveRange(p, S(2), S(4));
        var text = Exporter.ChapterMetadata(p, S(8));
        Assert.Contains("title=A\\=B", text);
        Assert.Contains("START=0\nEND=4000\ntitle=Start", text);
        Assert.Contains("START=4000\nEND=8000\ntitle=Save\\; done", text);
        Assert.DoesNotContain("cut away", text);
    }

    private static unsafe SKBitmap Render(AnnotationEvent a, double t)
    {
        // A fine checkerboard stands in for text: any readable trace of it shows up as strong contrast.
        var source = new SKBitmap(new SKImageInfo(320, 180, SKColorType.Bgra8888, SKAlphaType.Opaque));
        for (var y = 0; y < 180; y++) for (var x = 0; x < 320; x++) source.SetPixel(x, y, (x + y) % 2 == 0 ? SKColors.Black : SKColors.White);
        var result = new SKBitmap(source.Info);
        using var canvas = new SKCanvas(result);
        new Compositor(new RecordingProject { Width = 320, Height = 180, Duration = S(10), Events = [a] }).Draw(canvas, source, 320, 180, S(t));
        return result;
    }

    [Theory]
    [InlineData(AnnotationShape.Mask)] [InlineData(AnnotationShape.Blur)] [InlineData(AnnotationShape.Pixelate)]
    public void RedactionsHideEverythingFromTheirFirstFrameToTheirLast(AnnotationShape shape)
    {
        var a = new AnnotationEvent { Shape = shape, Start = S(1), Duration = S(2), X = 0.251, Y = 0.251, Width = 0.5, Height = 0.5, Color = "#000000" };
        foreach (var t in new[] { 1, 2, 2.999 })
        {
            using var b = Render(a, t);
            for (var y = 46; y < 135; y++)
                for (var x = 81; x < 240; x++)
                    Assert.True(Math.Abs(b.GetPixel(x, y).Red - b.GetPixel(x + 1, y).Red) < 40, $"detail visible at {x},{y} at {t} s");
        }
        using var after = Render(a, 3);
        Assert.Equal(255, Math.Abs(after.GetPixel(160, 90).Red - after.GetPixel(161, 90).Red));
    }

    [Fact]
    public void BoxesAreDrawnOnlyWhileActive()
    {
        var a = new AnnotationEvent { Start = S(1), Duration = S(1), X = 0.25, Y = 0.25, Width = 0.5, Height = 0.5, Color = "#FF0000", Thickness = 30, Animate = false };
        using var during = Render(a, 1.5); using var before = Render(a, 0.99);
        Assert.Equal(new SKColor(255, 0, 0), during.GetPixel(80, 90));
        Assert.NotEqual(new SKColor(255, 0, 0), before.GetPixel(80, 90));
    }

    /// <summary>How crisp a picture is: the average difference between neighbouring pixels.</summary>
    private static double Sharpness(SKBitmap b)
    {
        double sum = 0; var n = 0;
        for (var y = 1; y < b.Height - 1; y++) for (var x = 1; x < b.Width - 1; x++) { sum += Math.Abs(b.GetPixel(x, y).Red - b.GetPixel(x + 1, y).Red) + Math.Abs(b.GetPixel(x, y).Red - b.GetPixel(x, y + 1).Red); n++; }
        return sum / n;
    }

    [Fact]
    public void ZoomedTextStaysSharp()
    {
        // Small "text": thin strokes on white, as on a screen.
        var source = new SKBitmap(new SKImageInfo(640, 360, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using (var c = new SKCanvas(source))
        {
            c.Clear(SKColors.White);
            using var ink = new SKPaint { Color = SKColors.Black, IsAntialias = true, TextSize = 9 };
            for (var y = 12; y < 360; y += 11) c.DrawText("Approve the quote Q-1042 and send it to your manager. 0123456789", 4, y, ink);
        }
        var zoom = new ZoomEvent { Start = S(0), Duration = S(10), Scale = 2, CenterX = 0.5, CenterY = 0.5, EaseSeconds = 0.01 };
        var p = new RecordingProject { Width = 640, Height = 360, Duration = S(10), Events = [zoom] };
        using var sharp = new SKBitmap(source.Info);
        using (var canvas = new SKCanvas(sharp)) new Compositor(p).Draw(canvas, source, 640, 360, S(5));
        // What plain bilinear enlarging gives, as before.
        using var soft = new SKBitmap(source.Info);
        using (var canvas = new SKCanvas(soft)) canvas.DrawBitmap(source, new SKRect(160, 90, 480, 270), new SKRect(0, 0, 640, 360), new SKPaint { FilterQuality = SKFilterQuality.Low });
        var (a, b) = (Sharpness(sharp), Sharpness(soft));
        Assert.True(a > b * 1.15, $"zoomed sharpness {a:0.0} vs plain {b:0.0}");
        // Contrast is kept: black strokes stay dark, the white stays white (no grey haze, no ringing into it).
        var darkest = Enumerable.Range(0, 640 * 360).Min(i => sharp.GetPixel(i % 640, i / 640).Red);
        Assert.True(darkest < 40, $"darkest {darkest}");
        Assert.Equal(new SKColor(255, 255, 255), sharp.GetPixel(320, 359 - 1) is var w && w.Red > 250 ? new SKColor(255, 255, 255) : w);
        // At 1× nothing is resampled or sharpened: the frame comes through exactly.
        using var same = new SKBitmap(source.Info);
        using (var canvas = new SKCanvas(same)) new Compositor(p with { Events = [] }).Draw(canvas, source, 640, 360, S(5));
        Assert.Equal(source.GetPixel(100, 101), same.GetPixel(100, 101));
        Assert.Equal(0, Compositor.Sharpening(1));
    }

    [Fact]
    public void BoxStylesFillTheInsideOrNot()
    {
        var box = new AnnotationEvent { Start = S(0), Duration = S(5), X = 0.25, Y = 0.25, Width = 0.5, Height = 0.5, Color = "#FF0000", Thickness = 20, Animate = false };
        using var outline = Render(box, 1);
        using var tinted = Render(box with { Style = BoxStyle.Tinted }, 1);
        using var marker = Render(box with { Style = BoxStyle.Highlight }, 1);
        // The middle of an outline shows the picture untouched; a tinted box reddens it; a highlighter colours it but keeps the text readable.
        Assert.True(outline.GetPixel(160, 90) is var o && (o == SKColors.Black || o == SKColors.White));
        var t = tinted.GetPixel(161, 90); Assert.True(t.Red > t.Green + 20);
        var m1 = marker.GetPixel(160, 90); var m2 = marker.GetPixel(161, 90);
        Assert.True(Math.Abs(m1.Green - m2.Green) > 100, "the text under a highlighter stays readable");
        Assert.True(marker.GetPixel(80, 90) is var edge && (edge.Red != 255 || edge.Green != 0), "a highlighter has no outline");
    }

    [Fact]
    public void SilencesLeaveAMarginAroundSpeech()
    {
        var peaks = new float[500]; // 10 s
        for (var i = 0; i < 500; i++) peaks[i] = i is >= 100 and < 200 or >= 220 and < 300 ? 0.5f : 0;
        var found = MediaAnalysis.Silences(peaks);
        Assert.Equal([(S(0), S(1.75)), (S(6.25), S(10))], found); // the 0.4 s pause between words is kept
    }
}

public class MicLevelTests
{
    [Fact]
    public void LevelIsOnADecibelScale()
    {
        Assert.Equal(0, Showflow.Media.Capture.MicLevel.FromPeak(0));
        Assert.Equal(1, Showflow.Media.Capture.MicLevel.FromPeak(1), 3);
        Assert.Equal(0.5, Showflow.Media.Capture.MicLevel.FromPeak(0.001 * Math.Pow(10, 1.5)), 2); // −30 dB is halfway
        Assert.True(Showflow.Media.Capture.MicLevel.FromPeak(0.003) < Showflow.Media.Capture.MicLevel.Silence); // about −50 dB counts as silence
    }
}

public class SharpenTests
{
    /// <summary>The fast sharpen matches Skia's 3×3 convolution with the same kernel, away from the picture's edge (within 4 of 255: the amount is kept in 64ths).</summary>
    [Theory]
    [InlineData(0.1f)]
    [InlineData(0.32f)]
    public void MatchesSkiasConvolution(float a)
    {
        var info = new SkiaSharp.SKImageInfo(301, 97, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Opaque);
        using var source = new SkiaSharp.SKBitmap(info);
        using (var c = new SkiaSharp.SKCanvas(source))
        {
            c.Clear(new SkiaSharp.SKColor(245, 240, 230));
            using var ink = new SkiaSharp.SKPaint { Color = new SkiaSharp.SKColor(20, 60, 160), TextSize = 22, IsAntialias = true };
            c.DrawText("Approve the quote, then send", 6, 40, ink);
            using var red = new SkiaSharp.SKPaint { Color = SkiaSharp.SKColors.Red, IsAntialias = true };
            c.DrawCircle(250, 70, 18, red);
        }
        using var mine = new SkiaSharp.SKBitmap(info);
        Compositor.Sharpen(source, mine, a);
        using var theirs = new SkiaSharp.SKBitmap(info);
        using (var c = new SkiaSharp.SKCanvas(theirs))
        using (var paint = new SkiaSharp.SKPaint { ImageFilter = SkiaSharp.SKImageFilter.CreateMatrixConvolution(new SkiaSharp.SKSizeI(3, 3), [0, -a, 0, -a, 1 + 4 * a, -a, 0, -a, 0], 1, 0, new SkiaSharp.SKPointI(1, 1), SkiaSharp.SKShaderTileMode.Clamp, false) })
            c.DrawBitmap(source, 0, 0, paint);
        var worst = 0; var changed = 0; var mineOff = 0; var skiaOff = 0;
        for (var y = 1; y < info.Height - 1; y++)
            for (var x = 1; x < info.Width - 2; x++)
            {
                SkiaSharp.SKColor p = mine.GetPixel(x, y), q = theirs.GetPixel(x, y), s = source.GetPixel(x, y);
                worst = Math.Max(worst, Math.Max(Math.Abs(p.Red - q.Red), Math.Max(Math.Abs(p.Green - q.Green), Math.Abs(p.Blue - q.Blue))));
                if (p != s) changed++;
                int Ref(Func<SkiaSharp.SKColor, byte> ch) => Math.Clamp((int)Math.Round(ch(source.GetPixel(x, y)) * (1 + 4 * a) - a * (ch(source.GetPixel(x - 1, y)) + ch(source.GetPixel(x + 1, y)) + ch(source.GetPixel(x, y - 1)) + ch(source.GetPixel(x, y + 1)))), 0, 255);
                foreach (var f in new Func<SkiaSharp.SKColor, byte>[] { z => z.Red, z => z.Green, z => z.Blue })
                {
                    mineOff = Math.Max(mineOff, Math.Abs(f(p) - Ref(f)));
                    skiaOff = Math.Max(skiaOff, Math.Abs(f(q) - Ref(f)));
                }
                Assert.Equal(255, p.Alpha);
            }
        Assert.True(worst <= 4, $"differs by up to {worst}; against plain sums {mineOff} (mine), {skiaOff} (Skia)");
        Assert.True(changed > 500, "it sharpened something");
    }
}
