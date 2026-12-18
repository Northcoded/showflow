using Showflow.Core;
using Showflow.Media;
using Xunit;

namespace Showflow.Tests;

public class GuideStepTests
{
    private static AnnotationEvent Step(double at, string? label) => new() { Shape = AnnotationShape.Step, Start = TimeSpan.FromSeconds(at), Duration = TimeSpan.FromSeconds(3), X = 0.3, Y = 0.3, Width = 0.04, Height = 0.07, Text = label };

    /// <summary>The unit tests on the build machines run without FFmpeg; the packaged app's self-test covers guides there.</summary>
    private static bool HasFFmpeg() { try { FFmpeg.Start(["-version"]).Dispose(); return true; } catch (MediaException) { return false; } }

    private static async Task<string> Clip(string dir)
    {
        var video = Path.Combine(dir, "clip.mp4");
        using var ff = FFmpeg.Start(["-loglevel", "error", "-f", "lavfi", "-i", "color=c=gray:s=640x360:r=30:d=5", "-pix_fmt", "yuv420p", "-c:v", "libx264", "-y", video]);
        await ff.WaitForExitAsync();
        return video;
    }

    [Fact]
    public async Task NumberedStepsAreListedUnderTheirChapter()
    {
        if (!HasFFmpeg()) return;
        var dir = Directory.CreateTempSubdirectory("showflow-guide").FullName;
        try
        {
            var p = new RecordingProject { Title = "Make a deal", Width = 640, Height = 360, Duration = TimeSpan.FromSeconds(5),
                Events = [new MarkerEvent { Start = TimeSpan.Zero, Label = "Create the deal" }, Step(2, "Click Save"), Step(1, "Open Deals"), Step(1.5, null)] };
            Assert.Equal(1, await GuideWriter.WriteAsync(p, await Clip(dir), null, Path.Combine(dir, "g")));
            var md = await File.ReadAllTextAsync(Path.Combine(dir, "g", "guide.md"));
            Assert.Contains("## 1. Create the deal", md);
            Assert.Contains("1. Open Deals\n3. Click Save\n", md); // numbers match the picture; the unlabelled 2 is only in the picture
            Assert.Contains("<li value=\"3\">Click Save</li>", await File.ReadAllTextAsync(Path.Combine(dir, "g", "guide.html")));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task WithoutMarkersEachStepIsASection()
    {
        if (!HasFFmpeg()) return;
        var dir = Directory.CreateTempSubdirectory("showflow-guide").FullName;
        try
        {
            var p = new RecordingProject { Title = "Quick", Width = 640, Height = 360, Duration = TimeSpan.FromSeconds(5), Events = [Step(1, "Open Deals"), Step(3, null)] };
            Assert.Equal(2, await GuideWriter.WriteAsync(p, await Clip(dir), null, Path.Combine(dir, "g")));
            var md = await File.ReadAllTextAsync(Path.Combine(dir, "g", "guide.md"));
            Assert.Contains("## 1. Open Deals", md);
            Assert.Contains("## 2. Step 2", md);
            Assert.True(File.Exists(Path.Combine(dir, "g", "images", "step-02.png")));
        }
        finally { Directory.Delete(dir, true); }
    }
}
