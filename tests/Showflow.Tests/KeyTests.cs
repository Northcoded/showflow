using Showflow.Core;
using Showflow.Media;
using Showflow.Media.Capture;
using Showflow.Storage;
using SkiaSharp;
using Xunit;

namespace Showflow.Tests;

public class KeyTests
{
    [Theory]
    [InlineData(true, false, false, true, true)]   // Ctrl+S
    [InlineData(false, true, false, false, true)]  // Alt+Tab
    [InlineData(false, false, true, true, true)]   // Win+E
    [InlineData(false, false, false, true, false)] // plain typing: never
    [InlineData(true, true, false, true, false)]   // AltGr+Q types @ on some keyboards: never
    [InlineData(true, true, false, false, true)]   // Ctrl+Alt+Delete is fine
    public void OnlyShortcutsAreNoted(bool ctrl, bool alt, bool super, bool character, bool allowed) =>
        Assert.Equal(allowed, ShortcutReader.Allowed(ctrl, alt, super, character));

    private static SKBitmap Render(RecordingProject p, double t)
    {
        var source = new SKBitmap(new SKImageInfo(640, 360, SKColorType.Bgra8888, SKAlphaType.Opaque));
        source.Erase(new SKColor(200, 200, 200));
        var b = new SKBitmap(source.Info);
        using var c = new SKCanvas(b);
        new Compositor(p).Draw(c, source, 640, 360, TimeSpan.FromSeconds(t));
        return b;
    }

    [Fact]
    public void ShortcutsAreShownAsKeys()
    {
        var p = new RecordingProject { Width = 640, Height = 360, Duration = TimeSpan.FromSeconds(5), Events = [new KeyEvent { Start = TimeSpan.FromSeconds(1), Keys = "Ctrl+S" }] };
        int Dark(SKBitmap b) { var n = 0; for (var y = 280; y < 360; y++) for (var x = 220; x < 420; x++) if (b.GetPixel(x, y).Red < 60) n++; return n; }
        using var during = Render(p, 1.6); using var before = Render(p, 0.5); using var off = Render(p with { ShowKeys = false }, 1.6);
        Assert.True(Dark(during) > 600, $"keys drawn ({Dark(during)} dark pixels)");
        Assert.Equal(0, Dark(before));
        Assert.Equal(0, Dark(off));
        Assert.Equal(TimeSpan.FromSeconds(1.4), new KeyEvent().Duration);
    }

    [Fact]
    public async Task ShortcutsAreSavedWithTheProject()
    {
        var root = Path.Combine(Path.GetTempPath(), $"showflow-test-{Guid.NewGuid():N}");
        try
        {
            var store = new LocalProjectStore(root);
            var p = new RecordingProject { Title = "Keys", Events = [new KeyEvent { Start = TimeSpan.FromSeconds(2), Keys = "Ctrl+Shift+S" }], Frame = new() { Backdrop = Backdrop.Wallpaper, Wallpaper = 2, Aspect = AspectRatio.Tall } };
            await store.SaveAsync(p);
            var back = await store.LoadAsync(p.Id);
            Assert.Equal("Ctrl+Shift+S", Assert.IsType<KeyEvent>(Assert.Single(back!.Events)).Keys);
            Assert.Equal(AspectRatio.Tall, back.Frame.Aspect);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
