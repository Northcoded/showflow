namespace Showflow.Core;

/// <summary>
/// Where to draw a redrawn pointer at a moment, and how visible it is. The same answer for the preview and the
/// export, so the pointer is never somewhere else in the finished video.
/// </summary>
public static class Pointer
{
    public readonly record struct State(double X, double Y, int Shape, double Opacity, double Scale = 1);

    /// <summary>How far the pointer dips on a click, and how long the dip takes before and after it.</summary>
    public const double PressDepth = 0.2, PressBefore = 0.12, PressAfter = 0.22;

    /// <summary>How far back the smoothing looks. Short enough that clicks still land on what was clicked.</summary>
    public const double SmoothSeconds = 0.07;
    public const double StillSeconds = 1.5, FadeSeconds = 0.3;

    public static State? At(IReadOnlyList<CursorSample> track, PointerStyle style, double t, IReadOnlyList<double>? clicks = null)
    {
        if (track.Count == 0 || !style.Show || t < track[0].T - 0.05) return null;
        var i = Camera.IndexBefore(track, t);
        var here = track[i];
        if (here.Shape < 0) return null; // the pointer was hidden, say while typing
        var (x, y) = style.Smooth ? Smoothed(track, t) : (here.X, here.Y);
        var opacity = 1.0;
        if (style.HideWhenStill)
        {
            var still = t - LastMove(track, i);
            opacity = Math.Clamp(1 - (still - StillSeconds) / FadeSeconds, 0, 1);
            if (opacity <= 0) return null;
        }
        return new(x, y, here.Shape, opacity, style.PressEffect && clicks is { Count: > 0 } ? Press(clicks, t) : 1);
    }

    /// <summary>1 normally, dipping smoothly to 1 − PressDepth at each click.</summary>
    public static double Press(IReadOnlyList<double> clicks, double t)
    {
        var dip = 0.0;
        foreach (var c in clicks)
        {
            var d = t - c;
            if (d < -PressBefore || d > PressAfter) continue;
            var x = d < 0 ? 1 + d / PressBefore : 1 - d / PressAfter; // 0 at the edges, 1 at the click
            dip = Math.Max(dip, x * x * (3 - 2 * x));
        }
        return 1 - PressDepth * dip;
    }

    /// <summary>
    /// A weighted average of the path over the last few hundredths of a second, sampled evenly so that a burst of
    /// samples doesn't pull it. It trails the hand by a few milliseconds and removes the shake.
    /// </summary>
    public static (double X, double Y) Smoothed(IReadOnlyList<CursorSample> track, double t)
    {
        const int steps = 8;
        double sx = 0, sy = 0, sw = 0;
        for (var k = 0; k <= steps; k++)
        {
            var at = t - SmoothSeconds * k / steps;
            var w = 1 - (double)k / (steps + 1);
            var (x, y) = Along(track, at);
            sx += x * w; sy += y * w; sw += w;
        }
        return (sx / sw, sy / sw);
    }

    /// <summary>The path between samples, drawn as straight lines.</summary>
    public static (double X, double Y) Along(IReadOnlyList<CursorSample> track, double t)
    {
        var i = Camera.IndexBefore(track, t);
        var a = track[i];
        if (t <= a.T || i + 1 >= track.Count) return (a.X, a.Y);
        var b = track[i + 1];
        var f = (t - a.T) / Math.Max(1e-6, b.T - a.T);
        return (a.X + (b.X - a.X) * f, a.Y + (b.Y - a.Y) * f);
    }

    /// <summary>When the pointer last moved more than a hair, looking back from sample i.</summary>
    private static double LastMove(IReadOnlyList<CursorSample> track, int i)
    {
        const double hair = 0.002;
        var (x, y) = (track[i].X, track[i].Y);
        for (var k = i; k > 0; k--)
            if (Math.Abs(track[k - 1].X - x) > hair || Math.Abs(track[k - 1].Y - y) > hair || track[k - 1].Shape != track[i].Shape) return track[k].T;
        return track[0].T;
    }
}
