using Showflow.Core;
using Showflow.Media;
using SkiaSharp;
using Xunit;

namespace Showflow.Tests;

public class FrameTests
{
    private static readonly RecordingProject Wide = new() { Width = 1920, Height = 1080, Duration = TimeSpan.FromSeconds(5) };

    [Fact]
    public void ShapesGiveTheRightSizes()
    {
        Assert.Equal((1920, 1080), Framing.Size(Wide, 1080));
        Assert.Equal((1080, 1080), Framing.Size(Wide with { Frame = new() { Aspect = AspectRatio.Square } }, 1080));
        Assert.Equal((608, 1080), Framing.Size(Wide with { Frame = new() { Aspect = AspectRatio.Tall } }, 1080));
        Assert.Equal((864, 1080), Framing.Size(Wide with { Frame = new() { Aspect = AspectRatio.Portrait } }, 1080));
    }

    [Fact]
    public void TheRecordingFitsInsideThePadding()
    {
        Assert.Equal(new Framing.Box(0, 0, 1920, 1080), Framing.Content(Wide, 1920, 1080));
        var framed = Wide with { Frame = new() { Backdrop = Backdrop.Wallpaper, Padding = 0.1 } };
        var b = Framing.Content(framed, 1920, 1080);
        Assert.Equal(108, b.Y, 1); Assert.Equal(1080 - 216, b.Height, 1);
        Assert.Equal(16 / 9.0, b.Width / b.Height, 3); // never stretched
        // A tall video: the wide recording sits across the middle.
        var tall = Framing.Content(Wide with { Frame = new() { Backdrop = Backdrop.Wallpaper, Aspect = AspectRatio.Tall, Padding = 0.05 } }, 608, 1080);
        Assert.Equal(608 - 2 * 0.05 * 608, tall.Width, 1);
        Assert.Equal(540, tall.Y + tall.Height / 2, 1);
    }

    [Fact]
    public void TheFrameIsDrawnAroundTheRecording()
    {
        var source = new SKBitmap(new SKImageInfo(320, 180, SKColorType.Bgra8888, SKAlphaType.Opaque));
        source.Erase(new SKColor(255, 0, 0));
        var p = new RecordingProject { Width = 320, Height = 180, Duration = TimeSpan.FromSeconds(5), Frame = new() { Backdrop = Backdrop.Color, Color = "#0000FF", Padding = 0.1, Corners = 0.05 } };
        using var b = new SKBitmap(source.Info);
        using (var c = new SKCanvas(b)) new Compositor(p).Draw(c, source, 320, 180, TimeSpan.FromSeconds(1));
        Assert.Equal(new SKColor(0, 0, 255), b.GetPixel(4, 4)); // background in the corner
        Assert.Equal(new SKColor(255, 0, 0), b.GetPixel(160, 90)); // the recording in the middle
        var corner = Framing.Content(p, 320, 180);
        var at = b.GetPixel((int)corner.X + 1, (int)corner.Y + 1);
        Assert.True(at.Red < 200, "the corner is rounded off"); // the background shows through the rounded corner
        // The guide wants the plain picture.
        using var plain = new SKBitmap(source.Info);
        using (var c = new SKCanvas(plain)) new Compositor(p).Draw(c, source, 320, 180, TimeSpan.FromSeconds(1), plain: true);
        Assert.Equal(new SKColor(255, 0, 0), plain.GetPixel(4, 4));
    }

    [Fact]
    public void ZoomsAndThePointerStayInsideTheFrame()
    {
        var source = new SKBitmap(new SKImageInfo(320, 180, SKColorType.Bgra8888, SKAlphaType.Opaque));
        source.Erase(new SKColor(128, 128, 128));
        var p = new RecordingProject { Width = 320, Height = 180, Duration = TimeSpan.FromSeconds(5), PointerRedrawn = true,
            Frame = new() { Backdrop = Backdrop.Color, Color = "#0000FF", Padding = 0.1 },
            Events = [new ZoomEvent { Start = TimeSpan.Zero, Duration = TimeSpan.FromSeconds(5), Scale = 2, EaseSeconds = 0.01 }] };
        using var b = new SKBitmap(source.Info);
        using (var c = new SKCanvas(b)) new Compositor(p, [new CursorSample(0, 0.98, 0.5)]).Draw(c, source, 320, 180, TimeSpan.FromSeconds(1));
        Assert.Equal(new SKColor(0, 0, 255), b.GetPixel(318, 90)); // nothing spills over the background
        Assert.InRange(b.GetPixel(160, 90).Red, 120, 136);
    }
}
