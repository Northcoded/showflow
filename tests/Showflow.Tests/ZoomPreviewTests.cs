using Showflow.Core;
using Showflow.Media;
using Showflow.Media.Playback;
using SkiaSharp;
using Xunit;

namespace Showflow.Tests;

public class ZoomPreviewTests
{
    // Fine black and white stripes, one pixel wide: the detail that a small frame loses.
    private static SKBitmap Stripes(int w, int h)
    {
        var b = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque));
        for (var y = 0; y < h; y++) for (var x = 0; x < w; x++) b.SetPixel(x, y, (x * 1920 / w) % 2 == 0 ? SKColors.Black : SKColors.White);
        return b;
    }

    private static double Contrast(SKBitmap b)
    {
        double sum = 0; var n = 0;
        for (var y = b.Height / 3; y < b.Height * 2 / 3; y++) for (var x = b.Width / 3; x < b.Width * 2 / 3 - 1; x++) { sum += Math.Abs(b.GetPixel(x, y).Red - b.GetPixel(x + 1, y).Red); n++; }
        return sum / n;
    }

    private static SKBitmap Draw(RecordingProject p, SKBitmap source, int w, int h)
    {
        var o = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using var c = new SKCanvas(o);
        new Compositor(p).Draw(c, source, w, h, TimeSpan.FromSeconds(1));
        return o;
    }

    [Fact]
    public void ZoomsWhilePlayingUseTheFullFrame()
    {
        var p = new RecordingProject { Width = 1920, Height = 1080, Duration = TimeSpan.FromSeconds(3), Events = [new ZoomEvent { Start = TimeSpan.Zero, Duration = TimeSpan.FromSeconds(3), Scale = 2, CenterX = 0.5, CenterY = 0.5 }] };
        // The old preview: a 720p frame. The new one: the full frame, drawn at the same 720p size.
        using var small = Stripes(1280, 720); using var full = Stripes(1920, 1080);
        using var before = Draw(p, small, 1280, 720); using var after = Draw(p, full, 1280, 720);
        Assert.True(Contrast(after) > Contrast(before) * 1.5, $"full frame {Contrast(after):0.0}, 720p frame {Contrast(before):0.0}");
        Assert.True(PreviewPlayerSizes.Play(1920, 1080).Height == 1080 && PreviewPlayerSizes.Play(3840, 2160).Height == 1440 && PreviewPlayerSizes.Play(1280, 720).Height == 720);
    }
}

public class SharpZoomTests
{
    [Theory]
    [InlineData(3840, 2160, 2.0)]
    [InlineData(2560, 1440, 1.33)]
    [InlineData(1920, 1080, 1.0)]
    public void SharpZoomIsTheRecordingOverTheVideo(int w, int h, double expected) =>
        Assert.Equal(expected, Framing.SharpZoom(new RecordingProject { Width = w, Height = h }), 2);

    [Fact]
    public void PaddingLeavesRoomForMoreZoom() =>
        Assert.True(Framing.SharpZoom(new RecordingProject { Width = 3840, Height = 2160, Frame = new() { Backdrop = Backdrop.Wallpaper, Padding = 0.1 } }) > 2.3);
}
