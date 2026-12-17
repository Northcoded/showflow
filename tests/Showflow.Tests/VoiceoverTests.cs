using Showflow.Core;
using Showflow.Storage;
using Xunit;

namespace Showflow.Tests;

public class VoiceoverTests
{
    private static TimeSpan S(double s) => TimeSpan.FromSeconds(s);
    private static readonly RecordingProject Ten = new() { Duration = S(10), Width = 640, Height = 360 };
    private static VoiceoverEvent Take(double from, double to, double length) => new() { Start = S(from), Duration = S(to - from), TakeLength = S(length), File = $"voice-{from}-{length}.wav" };

    [Fact]
    public void ALongerTakeSlowsOnlyItsOwnStretchOfPicture()
    {
        var p = Voiceovers.Add(Ten, Take(2, 4, 3));
        Assert.Equal(11, Timeline.OutputDuration(p).TotalSeconds, 2);
        Assert.Equal(S(1), Timeline.ToOutput(p, S(1)));
        Assert.Equal(5, Timeline.ToOutput(p, S(4)).TotalSeconds, 2);
        Assert.Equal(S(10), Timeline.OutputDuration(Voiceovers.Remove(p, p.Events[0].Id)));
    }

    [Fact]
    public void AShorterTakeLeavesThePictureAlone() => Assert.Equal(S(10), Timeline.OutputDuration(Voiceovers.Add(Ten, Take(2, 4, 1))));

    [Fact]
    public void ASecondTryReplacesTheFirst()
    {
        var p = Voiceovers.Add(Voiceovers.Add(Ten, Take(2, 4, 3)), Take(2, 4, 1.5));
        Assert.Equal(S(1.5), Assert.Single(p.Events.OfType<VoiceoverEvent>()).TakeLength);
        Assert.Equal(S(10), Timeline.OutputDuration(p));
    }

    [Fact]
    public void TakesMoveWithCutsAndVanishWithTheirSentence()
    {
        var p = Voiceovers.Add(Ten, Take(5, 7, 1));
        Assert.Equal(S(3), Assert.Single(Voiceovers.InFinishedVideo(Timeline.RemoveRange(p, S(1), S(3)))).At);
        Assert.Empty(Voiceovers.InFinishedVideo(Timeline.RemoveRange(p, S(5), S(7))));
    }

    [Fact]
    public async Task TakesTravelInsideThePackage()
    {
        var root = Path.Combine(Path.GetTempPath(), $"showflow-test-{Guid.NewGuid():N}"); var store = new LocalProjectStore(Path.Combine(root, "a"));
        try
        {
            var p = Voiceovers.Add(Ten, Take(2, 4, 1));
            Directory.CreateDirectory(store.FolderOf(p.Id));
            await File.WriteAllTextAsync(Path.Combine(store.FolderOf(p.Id), "voice-2-1.wav"), "sound");
            await store.ExportPackageAsync(p, Path.Combine(root, "x.showflow"));
            var other = new LocalProjectStore(Path.Combine(root, "b")); var q = await other.ImportPackageAsync(Path.Combine(root, "x.showflow"));
            Assert.True(File.Exists(Path.Combine(other.FolderOf(q.Id), "voice-2-1.wav")));
            Assert.Equal(p.Events, q.Events);
            var copy = await store.DuplicateAsync(p);
            Assert.True(File.Exists(Path.Combine(store.FolderOf(copy.Id), "voice-2-1.wav")));
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("open zoho crm and zoho-deluge", "open Zoho CRM and Zoho Deluge")]
    [InlineData("Soho is not a sohoist", "Zoho is not a sohoist")]
    [InlineData("the show flow app, Show-Flow", "the Showflow app, Showflow")]
    [InlineData("costs $1 (zoho crm)", "costs $1 (Zoho CRM)")]
    public void TheWordListFixesNamesButNotPartsOfWords(string heard, string expected) =>
        Assert.Equal(expected, new WordList("Zoho CRM\n Zoho Deluge \n\nsoho = Zoho\nshow flow = Showflow\n= x\ny =").Correct(heard));

    [Fact]
    public void TheHintForWhisperStaysShort()
    {
        var w = new WordList(string.Join("\n", Enumerable.Range(0, 500).Select(i => $"Client number {i}")), "Acme");
        Assert.InRange(w.Prompt.Length, 100, 520);
        Assert.Contains("Acme", w.Terms);
        Assert.Equal("", new WordList("").Prompt);
    }
}
