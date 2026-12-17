using Showflow.Core;
using Xunit;

namespace Showflow.Tests;

public class CaptionTests
{
    private static TimeSpan S(double s) => TimeSpan.FromSeconds(s);
    private static CaptionEvent Says(double from, double to, string text) => new() { Start = S(from), Duration = S(to - from), Text = text };
    private static readonly RecordingProject Talk = new() { Duration = S(10), Width = 640, Height = 360, Events = [Says(1, 3, "Open the settings."), Says(3, 5, "Um, sorry, wrong page."), Says(6, 9, "Press save.")] };

    [Fact]
    public void WordsBecomeCaptionsAtSentencesAndPauses()
    {
        static SpokenWord W(string t, double a) => new(t, S(a), S(a + 0.3));
        var c = Captions.FromWords([W("Open", 0), W("the", 0.3), W("settings.", 0.6), W("Then", 1), W("press", 1.3), W("save", 3.5)]);
        Assert.Equal(["Open the settings.", "Then press", "save"], c.Select(x => x.Text));
        Assert.Equal((S(0), S(0.9)), (c[0].Start, c[0].End));
        var run = Captions.FromWords(Enumerable.Range(0, 100).Select(i => W("word", i * 0.1)));
        Assert.All(run, x => Assert.True(x.Text.Length <= 84 && x.Duration <= S(6.01)));
        Assert.All(run.Zip(run.Skip(1)), p => Assert.True(p.First.End <= p.Second.Start));
    }

    [Fact]
    public void LongCaptionsBreakAtACommaNotInTheMiddleOfAPhrase()
    {
        var words = "ask not what your country can do for you, ask what you can do for your country.".Split(' ').Select((t, i) => new SpokenWord(t, S(i * 0.5), S(i * 0.5 + 0.5)));
        Assert.Equal(["ask not what your country can do for you,", "ask what you can do for your country."], Captions.FromWords(words).Select(c => c.Text));
    }

    [Fact]
    public void SubtitlesFollowCutsAndSpeed()
    {
        var p = Timeline.RemoveRange(Talk, S(3), S(5));
        p = Timeline.Update(p, 2, c => c with { Speed = 2 });
        Assert.Equal("1\n00:00:01,000 --> 00:00:03,000\nOpen the settings.\n\n2\n00:00:03,500 --> 00:00:05,000\nPress save.\n\n", Captions.ToSrt(p));
    }

    [Fact]
    public void ACaptionAcrossASplitStaysInOnePiece() =>
        Assert.Single(Captions.InFinishedVideo(Timeline.Split(Talk with { Events = [Says(1, 3, "One")] }, S(2))));

    [Fact]
    public void ACutSentenceCanBePutBackWithoutUndoingOtherCuts()
    {
        var p = Timeline.RemoveRange(Timeline.RemoveRange(Talk, S(3), S(5)), S(9), S(10));
        Assert.Equal(S(9), Timeline.OutputDuration(Timeline.RestoreRange(p, S(3), S(5))));
    }

    [Fact]
    public void GuideStepsGetWhatWasSaidUpToTheNextMarker()
    {
        MarkerEvent a = new() { Start = S(0.5) }, b = new() { Start = S(5.5) };
        var p = Timeline.RemoveRange(Talk with { Events = [.. Talk.Events, a, b] }, S(3), S(5));
        Assert.Equal("Open the settings.", Captions.SaidAt(p, a));
        Assert.Equal("Press save.", Captions.SaidAt(p, b));
    }
}
