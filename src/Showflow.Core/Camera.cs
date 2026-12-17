namespace Showflow.Core;

/// <summary>The visible part of the recording: a centre point and how far in we are.</summary>
public readonly record struct CameraView(double X, double Y, double Scale)
{
    public static readonly CameraView Full = new(0.5, 0.5, 1);
    public bool IsFull => Scale <= 1.0001;
    /// <summary>Keeps the view inside the picture so a zoom never shows an empty border.</summary>
    public CameraView Clamped()
    {
        var s = Math.Max(1, Scale);
        var half = 0.5 / s;
        return new(Math.Clamp(X, half, 1 - half), Math.Clamp(Y, half, 1 - half), s);
    }
}

public static class Camera
{
    private static double Ease(double x)
    {
        x = Math.Clamp(x, 0, 1);
        return x * x * x * (x * (6 * x - 15) + 10); // smootherstep: no visible start or stop
    }

    /// <summary>Each zoom eases in and out inside its own range, so overlapping zooms pan straight from one to the next.</summary>
    public static CameraView At(IEnumerable<EditorEvent> events, TimeSpan t, IReadOnlyList<CursorSample>? cursor = null)
    {
        var view = CameraView.Full;
        foreach (var z in events.OfType<ZoomEvent>().Where(z => z.IsActiveAt(t)).OrderBy(z => z.Start))
        {
            var ease = Math.Max(0.001, Math.Min(z.EaseSeconds, z.Duration.TotalSeconds / 2));
            var weight = Math.Min(Ease((t - z.Start).TotalSeconds / ease), Ease((z.End - t).TotalSeconds / ease));
            var (x, y) = (z.CenterX, z.CenterY);
            if (z.FollowCursor && cursor is { Count: > 0 }) (x, y) = Smoothed(cursor, t.TotalSeconds);
            var target = new CameraView(x, y, z.Scale).Clamped();
            // Interpolating the zoom factor geometrically makes the movement feel even.
            var scale = view.Scale * Math.Pow(target.Scale / view.Scale, weight);
            view = new CameraView(view.X + (target.X - view.X) * weight, view.Y + (target.Y - view.Y) * weight, scale).Clamped();
        }
        return view;
    }

    /// <summary>Average pointer position around a moment: the camera follows without copying every twitch.</summary>
    private static (double, double) Smoothed(IReadOnlyList<CursorSample> cursor, double t)
    {
        const double radius = 0.75;
        double sx = 0, sy = 0, sw = 0;
        for (var i = IndexBefore(cursor, t - radius); i < cursor.Count && cursor[i].T <= t + radius; i++)
        {
            var w = Math.Max(0.0001, 1 - Math.Abs(cursor[i].T - t) / radius);
            sx += cursor[i].X * w; sy += cursor[i].Y * w; sw += w;
        }
        return (sx / sw, sy / sw);
    }

    /// <summary>Index of the last sample at or before t, or 0.</summary>
    public static int IndexBefore(IReadOnlyList<CursorSample> cursor, double t)
    {
        int lo = 0, hi = cursor.Count - 1;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (cursor[mid].T <= t) lo = mid; else hi = mid - 1;
        }
        return lo;
    }

    /// <summary>
    /// Suggests zooms from recorded clicks. Nearby clicks share one zoom and close-together zooms are joined,
    /// so the camera does not bounce in and out. Zooms placed by hand are kept and never overlapped.
    /// </summary>
    public static RecordingProject AddAutomaticZooms(RecordingProject p, double scale = 1.6)
    {
        TimeSpan lead = TimeSpan.FromSeconds(0.9), hold = TimeSpan.FromSeconds(1.8), join = TimeSpan.FromSeconds(3.5);
        var manual = p.Events.Where(e => e is not ZoomEvent { Automatic: true }).ToList();
        var groups = new List<List<ClickEvent>>();
        foreach (var click in p.Events.OfType<ClickEvent>().OrderBy(c => c.Start))
        {
            var last = groups.LastOrDefault();
            if (last is not null && click.Start - last[^1].Start < join) last.Add(click);
            else groups.Add([click]);
        }
        var zooms = new List<ZoomEvent>();
        foreach (var g in groups)
        {
            double minX = g.Min(c => c.X), maxX = g.Max(c => c.X), minY = g.Min(c => c.Y), maxY = g.Max(c => c.Y);
            var fit = Math.Min(scale, 0.8 / Math.Max(0.01, Math.Max(maxX - minX, maxY - minY)));
            if (fit < 1.15) continue; // clicks all over the screen: staying wide is better
            var start = g[0].Start - lead; if (start < TimeSpan.Zero) start = TimeSpan.Zero;
            var end = g[^1].Start + hold; if (end > p.Duration) end = p.Duration;
            if (manual.OfType<ZoomEvent>().Any(z => z.Start < end && start < z.End)) continue;
            zooms.Add(new ZoomEvent { Start = start, Duration = end - start, CenterX = (minX + maxX) / 2, CenterY = (minY + maxY) / 2, Scale = fit, Automatic = true });
        }
        return p with { Events = [.. manual, .. zooms] };
    }
}
