using Showflow.Core;
using Showflow.Media;
using SkiaSharp;
using Xunit;

namespace Showflow.Tests;

public class PointerTests
{
    private static readonly List<CursorSample> Track =
    [
        new(0, 0.1, 0.1), new(1, 0.5, 0.5), new(1.01, 0.505, 0.5), new(1.02, 0.5, 0.5), // a small shake at 1 s
        new(2, 0.5, 0.5, (int)PointerKind.Text), new(3, 0.8, 0.2, -1),
    ];

    [Fact]
    public void ThePointerFollowsThePathAndKeepsItsShape()
    {
        var style = new PointerStyle { Smooth = false };
        var (ax, ay) = Pointer.Along(Track, 0.5);
        Assert.Equal(0.3, ax, 6); Assert.Equal(0.3, ay, 6);
        var at = Pointer.At(Track, style, 2.5)!.Value;
        Assert.Equal(((int)PointerKind.Text, 0.5, 0.5), (at.Shape, at.X, at.Y));
        Assert.Null(Pointer.At(Track, style, 3.5)); // hidden while typing
        Assert.Null(Pointer.At(Track, style with { Show = false }, 0.5));
    }

    [Fact]
    public void SmoothingRemovesShakeButStaysClose()
    {
        // A hand holding still, shaking by a few pixels every 10 ms.
        var shaky = Enumerable.Range(0, 100).Select(i => new CursorSample(i * 0.01, 0.5 + (i % 2 == 0 ? 0.004 : -0.004), 0.5)).ToList();
        var worst = Enumerable.Range(20, 70).Max(i => Math.Abs(Pointer.At(shaky, new PointerStyle(), i * 0.01 + 0.003)!.Value.X - 0.5));
        Assert.True(worst < 0.0015, $"the shake is reduced to {worst:0.0000}");
        // Moving steadily, it trails the hand only slightly.
        var moving = Pointer.At(Track, new PointerStyle(), 0.5)!.Value;
        Assert.InRange(moving.X, 0.25, 0.3);
    }

    [Fact]
    public void AStillPointerFadesWhenAsked()
    {
        var style = new PointerStyle { HideWhenStill = true, Smooth = false };
        Assert.Equal(1, Pointer.At(Track, style, 1.5)!.Value.Opacity);
        var still = new List<CursorSample> { new(0, 0.2, 0.2), new(1, 0.5, 0.5) };
        Assert.Null(Pointer.At(still, style, 1 + Pointer.StillSeconds + Pointer.FadeSeconds + 0.01));
        Assert.InRange(Pointer.At(still, style, 1 + Pointer.StillSeconds + Pointer.FadeSeconds / 2)!.Value.Opacity, 0.4, 0.6);
        // A new shape counts as movement.
        Assert.Equal(1, Pointer.At(Track, style, 2.5)!.Value.Opacity);
    }

    [Fact]
    public void ThePointerDipsOnAClick()
    {
        double[] clicks = [2.0];
        Assert.Equal(1, Pointer.Press(clicks, 1.5));
        Assert.Equal(1 - Pointer.PressDepth, Pointer.Press(clicks, 2.0), 6);
        Assert.InRange(Pointer.Press(clicks, 2.1), 1 - Pointer.PressDepth, 0.999);
        Assert.Equal(1, Pointer.Press(clicks, 2.0 + Pointer.PressAfter + 0.01));
        Assert.Equal(1, Pointer.At(Track, new PointerStyle { PressEffect = false }, 1.5, [1.5])!.Value.Scale);
        Assert.True(Pointer.At(Track, new PointerStyle(), 1.5, [1.5])!.Value.Scale < 0.85);
    }

    [Fact]
    public void ARedrawnPointerIsDrawnSharpInsideAZoom()
    {
        var source = new SKBitmap(new SKImageInfo(640, 360, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using (var c = new SKCanvas(source)) c.Clear(new SKColor(128, 128, 128));
        var track = new List<CursorSample> { new(0, 0.5, 0.5) };
        var p = new RecordingProject { Width = 640, Height = 360, Duration = TimeSpan.FromSeconds(5), PointerRedrawn = true, PointerPixels = 32,
            Events = [new ZoomEvent { Start = TimeSpan.Zero, Duration = TimeSpan.FromSeconds(5), Scale = 3, CenterX = 0.5, CenterY = 0.5, EaseSeconds = 0.01 }] };
        using var b = new SKBitmap(source.Info);
        using (var canvas = new SKCanvas(b)) new Compositor(p, track).Draw(canvas, source, 640, 360, TimeSpan.FromSeconds(2));
        // The arrow's tip is at the centre; at 3x its black body is about 3 x 32 x 360/360 = 96 pixels tall.
        Assert.True(b.GetPixel(328, 360 / 2 + 30).Red < 60, "the body is dark");
        Assert.True(b.GetPixel(318, 180 + 30).Red > 200, "the white outline is there");
        Assert.InRange(b.GetPixel(300, 120).Red, 126, 130);
        // Drawn as a shape, the edge stays a crisp step instead of a blur: few in-between greys across it.
        var greys = Enumerable.Range(317, 24).Count(x => b.GetPixel(x, 180 + 50).Red is > 70 and < 190);
        Assert.True(greys <= 4, $"{greys} soft pixels across the edge");
        // Not redrawn: nothing is added to the picture.
        using var plain = new SKBitmap(source.Info);
        using (var canvas = new SKCanvas(plain)) new Compositor(p with { PointerRedrawn = false }, track).Draw(canvas, source, 640, 360, TimeSpan.FromSeconds(2));
        Assert.InRange(plain.GetPixel(328, 210).Red, 126, 130);
    }

    [Fact]
    public void SavedPointerPicturesLoadBack()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var pic = new SKBitmap(64, 64); pic.Erase(SKColors.Red);
            PointerArt.Save(folder, [(new PointerPicture(100, 4, 4, 2), pic)]);
            var loaded = PointerArt.Load(folder);
            Assert.Equal(64, loaded[100].Bitmap!.Width);
            Assert.Equal(2, loaded[100].PixelsPerUnit);
            Assert.Empty(PointerArt.Load(Path.Combine(folder, "none")));
        }
        finally { Directory.Delete(folder, true); }
    }
}
