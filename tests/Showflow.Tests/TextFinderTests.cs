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
    public void MisreadingsOfOneEmailCountAsOne()
    {
        Assert.True(PrivateText.SameText("mikesmithexampleorg", "readmikesmithexampleorg")); // a word run into it
        Assert.True(PrivateText.SameText("mikesmithexampleorg", "mikesmlthexampleorg"));     // a letter misread
        Assert.False(PrivateText.SameText("mikesmithexampleorg", "janedoeacmeco"));
        Assert.False(PrivateText.SameText("6135550142", "6135550199"));                         // different phone numbers stay apart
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

public class ScrollingCoverTests
{
    // Where the email's text sits at a moment. Smooth: still for 1 s, scrolls up 300 px over 2 s, then still.
    // Wheel: four jumps of 120 px from one frame to the next, as a mouse wheel does, then still.
    private static float Top(bool wheel, double t) => wheel
        ? 620 - 120 * (float)Math.Clamp(Math.Floor((t - 1) / 0.25) + 1, 0, 4)
        : 520 - 300 * (float)Math.Clamp((t - 1) / 2, 0, 1);

    private static async Task<(string Video, float X0, float Width)> MakeAsync(string dir, bool wheel)
    {
        const int fps = 30; const double seconds = 5;
        var video = Path.Combine(dir, "scroll.mp4");
        SKColor page = wheel ? new SKColor(38, 38, 36) : new SKColor(248, 248, 248), ink = wheel ? new SKColor(225, 225, 220) : new SKColor(30, 30, 30);
        using var paint = new SKPaint { Color = ink, TextSize = 24, IsAntialias = true, Typeface = SKTypeface.FromFamilyName("DejaVu Serif") };
        var width = paint.MeasureText("billing.contact@northside.ca");
        var x0 = 600 + paint.MeasureText("Contact: ");
        using (var ff = FFmpeg.Start(["-loglevel", "error", "-f", "rawvideo", "-pix_fmt", "bgra", "-s", "1280x720", "-r", $"{fps}", "-i", "pipe:0", "-pix_fmt", "yuv420p", "-c:v", "libx264", "-crf", "18", "-y", video], input: true))
        {
            using var bitmap = new SKBitmap(new SKImageInfo(1280, 720, SKColorType.Bgra8888, SKAlphaType.Premul));
            using var c = new SKCanvas(bitmap);
            using var highlight = new SKPaint { Color = new SKColor(45, 90, 170) };
            for (var f = 0; f < fps * seconds; f++)
            {
                var t = f / (double)fps;
                var top = Top(wheel, t);
                c.Clear(page);
                if (wheel && t >= 2.6) c.DrawRect(560, top - 24, 560, 32, highlight); // the user selects the line
                // A page of other lines scrolling along with it, as a real page does.
                for (var line = -12; line < 30; line++) c.DrawText($"Invoice line {line}: Widgets and parts, quantity {line * 7 % 13}", 120, top + 60 * line - 300, paint);
                c.DrawText("Contact: billing.contact@northside.ca", 600, top, paint);
                await ff.StandardInput.BaseStream.WriteAsync(bitmap.Bytes);
            }
            ff.StandardInput.Close();
            await ff.WaitForExitAsync();
        }
        return (video, x0, width);
    }

    /// <summary>Every frame of the email must be inside the cover; returns how many frames it was oversized.</summary>
    private static int CheckEveryFrame(Showflow.Core.AnnotationEvent cover, bool wheel, float x0, float width)
    {
        const int fps = 30; const double seconds = 5;
        var large = 0;
        for (var f = 0; f < fps * seconds; f++)
        {
            var t = TimeSpan.FromSeconds(f / (double)fps);
            if (cover.At(t).Height * 720 > 80) large++;
            Assert.True(cover.IsActiveAt(t), $"covered at {t.TotalSeconds:0.00} s");
            var at = cover.At(t);
            var top = Top(wheel, t.TotalSeconds);
            double left = at.X * 1280, right = (at.X + at.Width) * 1280, up = at.Y * 720, down = (at.Y + at.Height) * 720;
            var ok = left <= x0 + 2 && right >= x0 + width - 2 && up <= top - 17 + 3 && down >= top + 5 - 3;
            Assert.True(ok, $"at {t.TotalSeconds:0.00} s the email is at y {top - 17:0}–{top + 5:0}, the cover at {up:0}–{down:0}, x {left:0}–{right:0} for {x0:0}–{x0 + width:0}");
        }
        return large;
    }

    /// <summary>Find's Cover button: picked from the first sighting, the cover follows the line once the page scrolls.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FindCoverFollowsScrollingText(bool wheel)
    {
        if (!TextFinder.IsReady) return;
        var dir = Directory.CreateTempSubdirectory("showflow-findscroll").FullName;
        try
        {
            var (video, x0, width) = await MakeAsync(dir, wheel);
            var p = new Showflow.Core.RecordingProject { Width = 1280, Height = 720, Duration = TimeSpan.FromSeconds(5) };
            var lines = await ScreenIndex.BuildAsync(video, p, every: 0.5);
            var chosen = ScreenIndex.Search(lines, "northside").OrderBy(l => l.Start).First();
            var cover = await PrivateText.CoverLineAsync(video, p, lines, chosen);
            Assert.NotNull(cover.Path);
            var large = CheckEveryFrame(cover, wheel, x0, width);
            Assert.True(large <= (wheel ? 4 * 6 : 0), $"{large} frames with an oversized cover");
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>The same words before and after a scroll join up; the same words somewhere else at the same time don't.</summary>
    [Fact]
    public void TrackJoinsSightingsOfOneLine()
    {
        ScreenLine L(double y, double from, double to, double x = 0.5) => new("billing.contact@northside.ca", x, y, 0.2, 0.03, TimeSpan.FromSeconds(from), TimeSpan.FromSeconds(to));
        var start = L(0.7, 0, 2);
        var all = new List<ScreenLine> { start, L(0.5, 2, 3), L(0.3, 3, 6), L(0.69, 2, 6, x: 0.05), L(0.3, 20, 22),
            new("Something else", 0.5, 0.6, 0.2, 0.03, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3)) };
        var track = PrivateText.Track(all, all[1]);
        Assert.Equal([0.7, 0.5, 0.3], track.Select(l => l.Y));
        Assert.All(track, l => Assert.Equal(0.5, l.X));
    }

    /// <summary>The cover follows an email while the page scrolls, every frame, not just at each look.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)] // dark page, wheel jumps, and the email gets selected (highlighted) after it stops
    public async Task CoverFollowsScrollingText(bool wheel)
    {
        if (!TextFinder.IsReady) return;
        var dir = Directory.CreateTempSubdirectory("showflow-scroll").FullName;
        try
        {
            const int fps = 30; const double seconds = 5;
            var (video, x0, width) = await MakeAsync(dir, wheel);
            var p = new Showflow.Core.RecordingProject { Width = 1280, Height = 720, Duration = TimeSpan.FromSeconds(seconds) };
            var finds = (await PrivateText.ScanAsync(video, p)).Where(x => x.Kind == "Email address").ToList();
            var find = Assert.Single(finds); // one email, one cover, even if it was read slightly differently at times
            Assert.NotNull(find.Path);
            var cover = PrivateText.Covers(p, [find]).Single();
            // The control: a cover that stays put leaves the email showing once it has scrolled.
            Assert.False((cover with { Path = null }).Y * 720 <= Top(wheel, 3.5) - 17 + 3, "a still cover wouldn't follow");
            var large = CheckEveryFrame(cover, wheel, x0, width);
            Assert.True(large <= (wheel ? 4 * 6 : 0), $"{large} frames with an oversized cover");
        }
        finally { Directory.Delete(dir, true); }
    }
}

public class FindHighlightTests
{
    [Fact]
    public void HighlightCoversTheMatchedLettersWhateverTheSpacing()
    {
        Assert.Equal((6, 7), ScreenIndex.Locate("Click Approve to send", "approve"));
        Assert.Equal((0, 11), ScreenIndex.Locate("Create Deal now", "createdeal")); // spaces ignored, but kept in the highlight
        Assert.Equal((0, 0), ScreenIndex.Locate("Nothing here", "invoice"));
    }
}
