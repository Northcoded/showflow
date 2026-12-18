using Showflow.Media;
using SkiaSharp;
using Xunit;

namespace Showflow.Tests;

public class TextFinderTests
{
    [Fact]
    public void FindsEmailsPhonesAndCards()
    {
        Assert.Equal("Email address", Assert.Single(PrivateText.In("Contact: jane.doe@acme.co today")).Kind);
        Assert.Equal("Phone number", Assert.Single(PrivateText.In("Call (613) 555-0142 now")).Kind);
        Assert.Equal("Phone number", Assert.Single(PrivateText.In("613-555-0142")).Kind);
        Assert.Equal("Card number", Assert.Single(PrivateText.In("Visa 4111 1111 1111 1111")).Kind);
        Assert.Empty(PrivateText.In("Invoice 2026 total 1,250.00"));
        Assert.Empty(PrivateText.In("Order 1234 5678 9012 3456")); // not a valid card number
    }

    [Fact]
    public void FindsWhereAlongTheLine()
    {
        var (_, from, to) = Assert.Single(PrivateText.In("Email: a@b.com"));
        Assert.Equal(7 / 14.0, from, 3);
        Assert.Equal(1.0, to, 3);
    }

    /// <summary>Runs where the models are present: SHOWFLOW_MODELS pointing at a folder that holds them.</summary>
    [Fact]
    public void ReadsTextInAPicture()
    {
        if (!TextFinder.IsReady) return;
        using var bitmap = new SKBitmap(new SKImageInfo(1280, 720, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using (var c = new SKCanvas(bitmap))
        using (var paint = new SKPaint { Color = new SKColor(30, 30, 30), TextSize = 22, IsAntialias = true, Typeface = SKTypeface.FromFamilyName("DejaVu Sans") })
        {
            c.Clear(SKColors.White);
            c.DrawText("Customer: jane.doe@acme.com", 80, 200, paint);
            c.DrawText("Phone: (613) 555-0142", 80, 300, paint);
            c.DrawText("Settings", 900, 100, paint);
        }
        using var reader = new ScreenTextReader();
        var lines = reader.Read(bitmap);
        var all = string.Join(" | ", lines.Select(l => l.Text));
        Assert.Contains(lines, l => l.Text.Contains("jane.doe@acme.com"));
        Assert.Contains(lines, l => PrivateText.In(l.Text).Any(f => f.Kind == "Phone number"));
        Assert.Contains("Settings", all);
        var email = lines.First(l => l.Text.Contains('@')).Box;
        Assert.InRange(email.MidY, 180, 205);
    }
}

public class PrivateScanTests
{
    /// <summary>A short video with an email on screen: the scan finds it once, in the right place, for the whole time.</summary>
    [Fact]
    public async Task ScanCoversAnEmailForAsLongAsItShows()
    {
        if (!TextFinder.IsReady) return;
        var dir = Directory.CreateTempSubdirectory("showflow-scan").FullName;
        try
        {
            using (var bitmap = new SKBitmap(new SKImageInfo(1280, 720, SKColorType.Bgra8888, SKAlphaType.Opaque)))
            {
                using (var c = new SKCanvas(bitmap))
                using (var paint = new SKPaint { Color = new SKColor(30, 30, 30), TextSize = 24, IsAntialias = true, Typeface = SKTypeface.FromFamilyName("DejaVu Sans") })
                { c.Clear(new SKColor(245, 245, 245)); c.DrawText("Account owner: mike.smith@example.org", 300, 400, paint); c.DrawText("Dashboard", 60, 60, paint); }
                using var f = File.Create(Path.Combine(dir, "still.png")); bitmap.Encode(f, SKEncodedImageFormat.Png, 100);
            }
            var video = Path.Combine(dir, "clip.mp4");
            using (var ff = FFmpeg.Start(["-loglevel", "error", "-loop", "1", "-i", Path.Combine(dir, "still.png"), "-t", "3", "-r", "30", "-pix_fmt", "yuv420p", "-c:v", "libx264", "-y", video]))
                await ff.WaitForExitAsync();
            var p = new Showflow.Core.RecordingProject { Width = 1280, Height = 720, Duration = TimeSpan.FromSeconds(3) };
            var finds = await PrivateText.ScanAsync(video, p);
            var find = Assert.Single(finds);
            Assert.Equal("Email address", find.Kind);
            Assert.True(find.Start <= TimeSpan.FromSeconds(0.1) && find.End >= TimeSpan.FromSeconds(2.9), $"{find.Start}–{find.End}");
            Assert.InRange(find.Y * 720, 370, 395);
            Assert.True(find.X * 1280 > 450 && (find.X + find.Width) * 1280 > 720, $"{find.X * 1280:0}–{(find.X + find.Width) * 1280:0}");
            // Polish turns it into one cover, and a second Polish doesn't add another.
            var covers = PrivateText.Covers(p, finds);
            Assert.Single(covers);
            Assert.Empty(PrivateText.Covers(p with { Events = [.. covers] }, finds));
        }
        finally { Directory.Delete(dir, true); }
    }
}

public class ScreenIndexTests
{
    [Fact]
    public void SearchIgnoresCaseSpacesAndPunctuation()
    {
        var lines = new List<ScreenLine> { new("Create Deal", 0, 0, 0.1, 0.02, TimeSpan.Zero, TimeSpan.FromSeconds(2)), new("Save", 0, 0.1, 0.05, 0.02, TimeSpan.Zero, TimeSpan.FromSeconds(2)) };
        Assert.Single(ScreenIndex.Search(lines, "create-deal"));
        Assert.Single(ScreenIndex.Search(lines, "CREATEDEAL"));
        Assert.Empty(ScreenIndex.Search(lines, "  "));
    }

    /// <summary>Text that changes partway through: each line is found for the time it showed, and the index is kept.</summary>
    [Fact]
    public async Task ReadsWhatWasOnScreenAndWhen()
    {
        if (!TextFinder.IsReady) return;
        var dir = Directory.CreateTempSubdirectory("showflow-index").FullName;
        try
        {
            foreach (var (name, words) in new[] { ("a.png", "Create Deal"), ("b.png", "Save changes") })
            {
                using var bitmap = new SKBitmap(new SKImageInfo(1280, 720, SKColorType.Bgra8888, SKAlphaType.Opaque));
                using (var c = new SKCanvas(bitmap))
                using (var paint = new SKPaint { Color = new SKColor(30, 30, 30), TextSize = 28, IsAntialias = true, Typeface = SKTypeface.FromFamilyName("DejaVu Sans") })
                { c.Clear(new SKColor(245, 245, 245)); c.DrawText(words, 400, 360, paint); }
                using var f = File.Create(Path.Combine(dir, name)); bitmap.Encode(f, SKEncodedImageFormat.Png, 100);
            }
            var video = Path.Combine(dir, "recording.mp4");
            using (var ff = FFmpeg.Start(["-loglevel", "error", "-loop", "1", "-t", "3", "-i", Path.Combine(dir, "a.png"), "-loop", "1", "-t", "3", "-i", Path.Combine(dir, "b.png"),
                "-filter_complex", "[0][1]concat=n=2:v=1,fps=30,format=yuv420p", "-c:v", "libx264", "-y", video]))
                await ff.WaitForExitAsync();
            var p = new Showflow.Core.RecordingProject { Width = 1280, Height = 720, Duration = TimeSpan.FromSeconds(6) };
            var lines = await ScreenIndex.BuildAsync(video, p);
            var deal = Assert.Single(ScreenIndex.Search(lines, "create deal"));
            Assert.Equal(TimeSpan.Zero, deal.Start);
            Assert.InRange(deal.End.TotalSeconds, 3, 4);
            var save = Assert.Single(ScreenIndex.Search(lines, "save"));
            Assert.InRange(save.Start.TotalSeconds, 3, 3.01);
            Assert.Equal(TimeSpan.FromSeconds(6), save.End);
            Assert.Equal(lines.Count, ScreenIndex.Load(video)!.Count);
            File.SetLastWriteTimeUtc(video, DateTime.UtcNow.AddMinutes(1)); // a changed recording needs reading again
            Assert.Null(ScreenIndex.Load(video));
        }
        finally { Directory.Delete(dir, true); }
    }
}
