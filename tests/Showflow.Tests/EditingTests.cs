using Showflow.Core;
using Xunit;

namespace Showflow.Tests;

public class EditingTests
{
    private static TimeSpan S(double s) => TimeSpan.FromSeconds(s);
    private static readonly RecordingProject Ten = new() { Duration = S(10), Width = 1920, Height = 1080, FrameRate = 30 };

    [Fact]
    public void CutsKeepTheWholeRecordingAndCanBeUndone()
    {
        var p = Timeline.RemoveRange(Ten, S(2), S(5));
        Assert.Equal(S(7), Timeline.OutputDuration(p));
        Assert.Equal(3, p.Clips.Count);
        Assert.Equal((S(0), S(10)), (p.Clips[0].Start, p.Clips[^1].End));
        Assert.Equal(S(3), Timeline.ToOutput(p, S(6)));
        Assert.Equal(S(2), Timeline.ToOutput(p, S(4)));
        Assert.True(Timeline.IsRemoved(p, S(4)));
        Assert.Equal(S(10), Timeline.OutputDuration(Timeline.Update(p, 1, c => c with { Removed = false })));
    }

    [Fact]
    public void TrimmingBothEndsAndSpeedCombine()
    {
        var p = Timeline.TrimEnd(Timeline.TrimStart(Ten, S(1)), S(9));
        Assert.Equal(S(8), Timeline.OutputDuration(p));
        p = Timeline.Update(p, 1, c => c with { Speed = 2 });
        Assert.Equal(S(4), Timeline.OutputDuration(p));
        Assert.Equal(S(1), Timeline.ToOutput(p, S(3)));
    }

    [Fact]
    public void SomethingIsAlwaysLeft()
    {
        Assert.Same(Ten, Timeline.RemoveRange(Ten, S(0), S(10)));
        Assert.Same(Ten, Timeline.Update(Ten, 0, c => c with { Removed = true }));
        Assert.Same(Ten, Timeline.Split(Ten, S(0.01)));
    }

    [Fact]
    public void CameraEasesInHoldsAndReturnsWithoutShowingABorder()
    {
        var z = new ZoomEvent { Start = S(2), Duration = S(4), CenterX = 0, CenterY = 1, Scale = 2, EaseSeconds = 1 };
        Assert.True(Camera.At([z], S(1.9)).IsFull);
        Assert.Equal(new CameraView(0.25, 0.75, 2), Camera.At([z], S(4)));
        Assert.InRange(Camera.At([z], S(2.5)).Scale, 1.3, 1.5);
        Assert.True(Camera.At([z], S(6)).IsFull);
        for (var t = 2.0; t < 6; t += 0.05)
        {
            var v = Camera.At([z], S(t));
            Assert.True(v.X - 0.5 / v.Scale >= -1e-9 && v.Y + 0.5 / v.Scale <= 1 + 1e-9);
        }
    }

    [Fact]
    public void FollowingThePointerMovesTheCamera()
    {
        var path = Enumerable.Range(0, 601).Select(i => new CursorSample(i / 60.0, i / 600.0, 0.5)).ToList();
        var z = new ZoomEvent { Start = S(0), Duration = S(10), Scale = 2, EaseSeconds = 0.1, FollowCursor = true };
        Assert.InRange(Camera.At([z], S(4), path).X, 0.38, 0.42);
        Assert.InRange(Camera.At([z], S(6), path).X, 0.58, 0.62);
    }

    [Fact]
    public void SuggestedZoomsGroupClicksAndRespectManualOnes()
    {
        ClickEvent Click(double t, double x) => new() { Start = S(t), X = x, Y = 0.5 };
        var manual = new ZoomEvent { Start = S(7), Duration = S(2) };
        var p = Camera.AddAutomaticZooms(Ten with { Events = [Click(1, 0.4), Click(2, 0.5), Click(7.5, 0.1), manual] });
        var auto = Assert.Single(p.Events.OfType<ZoomEvent>(), z => z.Automatic);
        Assert.Equal(0.45, auto.CenterX, 3);
        Assert.Contains(manual, p.Events);
        Assert.Equal(p.Events.Count, Camera.AddAutomaticZooms(p).Events.Count); // running it twice changes nothing
        var spread = Camera.AddAutomaticZooms(Ten with { Events = [Click(1, 0.02), Click(2, 0.98)] });
        Assert.Empty(spread.Events.OfType<ZoomEvent>());
    }

    [Fact]
    public void OneDragIsOneUndoStep()
    {
        var h = new EditHistory(Ten);
        var a = new AnnotationEvent { Start = S(1), Duration = S(1) };
        h.AddEvent(a);
        for (var i = 1; i <= 5; i++) h.ReplaceEvent(a with { X = i / 10.0 }, "drag");
        h.EndMerge();
        h.ReplaceEvent(a with { X = 0.9 }, "drag");
        h.Undo(); Assert.Equal(0.5, ((AnnotationEvent)h.Current.Events[0]).X);
        h.Undo(); Assert.Equal(0, ((AnnotationEvent)h.Current.Events[0]).X);
        h.Undo(); Assert.Empty(h.Current.Events);
        h.Redo(); h.Redo(); Assert.Equal(0.5, ((AnnotationEvent)h.Current.Events[0]).X);
    }

    [Theory]
    [InlineData("5:30", 330)] // version 0.0.1 stored this as five and a half hours
    [InlineData("90", 90)]
    [InlineData("0:01:15.5", 75.5)]
    public void TimesAreReadTheWayPeopleWriteThem(string text, double seconds)
    {
        Assert.True(TimeText.TryParse(text, out var t));
        Assert.Equal(seconds, t.TotalSeconds, 3);
    }

    [Theory]
    [InlineData("")] [InlineData("abc")] [InlineData("1:75")] [InlineData("-5")] [InlineData("1:2:3:4")] [InlineData("1e9")]
    public void NonsenseTimesAreRefused(string text) => Assert.False(TimeText.TryParse(text, out _));
}
