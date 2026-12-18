using Showflow.Core;
using Showflow.Media;
using SkiaSharp;
using Xunit;

namespace Showflow.Tests;

public class StepTests
{
    private static AnnotationEvent Step(double at, string? text = null) => new() { Shape = AnnotationShape.Step, Start = TimeSpan.FromSeconds(at), Duration = TimeSpan.FromSeconds(3), X = 0.3, Y = 0.3, Width = 0.04, Height = 0.07, Color = "#3B82F6", Text = text };

    [Fact]
    public void StepsNumberThemselvesInTimelineOrder()
    {
        AnnotationEvent a = Step(5), b = Step(1), c = Step(9);
        var all = new List<EditorEvent> { a, b, c };
        Assert.Equal([2, 1, 3], new[] { a, b, c }.Select(s => Steps.Number(all, s)));
        all.Remove(b); // deleting the first renumbers the rest
        Assert.Equal([1, 2], new[] { a, c }.Select(s => Steps.Number(all, s)));
    }

    [Fact]
    public void OldNumbersAreNotLabels()
    {
        Assert.Null(Steps.Label(Step(0, "3")));
        Assert.Null(Steps.Label(Step(0, "  ")));
        Assert.Equal("Click Save", Steps.Label(Step(0, " Click Save ")));
    }

    [Fact]
    public void ALabelReachesOutFromTheNumber()
    {
        int Blue(RecordingProject p)
        {
            var source = new SKBitmap(new SKImageInfo(640, 360, SKColorType.Bgra8888, SKAlphaType.Opaque)); source.Erase(SKColors.White);
            using var o = new SKBitmap(source.Info); using var c = new SKCanvas(o);
            new Compositor(p).Draw(c, source, 640, 360, TimeSpan.FromSeconds(1));
            var n = 0; for (var y = 0; y < 360; y++) for (var x = 260; x < 640; x++) { var px = o.GetPixel(x, y); if (px.Blue > 200 && px.Red < 120) n++; }
            return n;
        }
        var bare = new RecordingProject { Width = 640, Height = 360, Duration = TimeSpan.FromSeconds(5), Events = [Step(0)] };
        var labelled = bare with { Events = [Step(0, "Click Save to keep it")] };
        Assert.True(Blue(labelled) > Blue(bare) + 800, $"{Blue(labelled)} vs {Blue(bare)}");
    }
}
