using Showflow.Core;

namespace Showflow.Media;

/// <summary>
/// Follows a box through a stretch of a recording ten times a second, by finding the same picture again in each next
/// frame: how text moves when a page scrolls. Known positions (where the text reader saw it) put it back on course, so
/// it can't drift far. Works on a half-size grey copy, streamed, so long stretches need little memory.
/// </summary>
public static class MotionTracker
{
    public const double Rate = 10;

    /// <summary>A place the box is known to be: its top-left corner, 0–1 of the picture.</summary>
    public sealed record Anchor(TimeSpan T, double X, double Y);

    public static async Task<List<PathPoint>> FollowAsync(string file, RecordingProject p, TimeSpan from, TimeSpan to, double width, double height,
        IReadOnlyList<Anchor> anchors, CancellationToken ct = default)
    {
        int w = Math.Max(2, p.Width / 2 & ~1), h = Math.Max(2, p.Height / 2 & ~1);
        int bw = Math.Max(4, (int)Math.Round(width * w)), bh = Math.Max(4, (int)Math.Round(height * h));
        var count = Math.Max(1, (int)Math.Round((to - from).TotalSeconds * Rate) + 1);
        var points = new (double X, double Y)?[count];
        // Anchors land on the nearest frame of the ten-a-second stream.
        var fixedAt = new Dictionary<int, (double X, double Y)>();
        foreach (var a in anchors)
        {
            var k = (int)Math.Round((a.T - from).TotalSeconds * Rate);
            if (k >= 0 && k < count) fixedAt[k] = (a.X * w, a.Y * h);
        }
        if (fixedAt.Count == 0) return [];
        var first = fixedAt.Keys.Min();

        using var ff = FFmpeg.Start(["-loglevel", "error", "-ss", FFmpeg.N(from), "-i", file, "-t", FFmpeg.N(to - from + TimeSpan.FromSeconds(0.5 / Rate)),
            "-an", "-vf", $"fps={FFmpeg.N(Rate)},scale={w}:{h}:flags=area,format=gray", "-f", "rawvideo", "-pix_fmt", "gray", "pipe:1"], output: true);
        await using var stream = ff.StandardOutput.BaseStream;
        var before = new List<byte[]>(); // frames before the first anchor, followed backwards once it's known
        byte[]? previous = null; (double X, double Y) at = default;
        for (var k = 0; k < count; k++)
        {
            var frame = new byte[w * h];
            if (!await ReadAll(stream, frame, ct)) { count = k; break; }
            if (k < first) { before.Add(frame); continue; }
            if (fixedAt.TryGetValue(k, out var known)) at = known;
            else if (previous is not null) at = Match(previous, frame, w, h, at, bw, bh);
            points[k] = at; previous = frame;
            if (k == first)
            {
                var back = at; var later = frame;
                for (var j = before.Count - 1; j >= 0; j--) { back = Match(later, before[j], w, h, back, bw, bh); points[j] = back; later = before[j]; }
                before.Clear();
            }
        }
        try { ff.Kill(); } catch (InvalidOperationException) { }
        var path = new List<PathPoint>();
        for (var k = 0; k < count; k++)
            if (points[k] is var (x, y))
                path.Add(new PathPoint((from + TimeSpan.FromSeconds(k / Rate)).TotalSeconds, x / w, y / h));
        return Simplify(path);
    }

    private static async Task<bool> ReadAll(Stream s, byte[] buffer, CancellationToken ct)
    {
        var done = 0;
        while (done < buffer.Length) { var n = await s.ReadAsync(buffer.AsMemory(done), ct); if (n == 0) return false; done += n; }
        return true;
    }

    /// <summary>
    /// Where the box at <paramref name="at"/> in one frame went in the next: the best match nearby, searched coarsely and
    /// then finely. Scrolling can move it a lot in a tenth of a second, so the search reaches far up and down.
    /// </summary>
    internal static (double X, double Y) Match(byte[] from, byte[] to, int w, int h, (double X, double Y) at, int bw, int bh)
    {
        int x0 = (int)Math.Round(at.X), y0 = (int)Math.Round(at.Y);
        // Only the part of the box inside the picture can be compared.
        int cx = Math.Max(0, x0), cy = Math.Max(0, y0), cw = Math.Min(w, x0 + bw) - cx, ch = Math.Min(h, y0 + bh) - cy;
        if (cw < 4 || ch < 3) return at;
        long Cost(int dx, int dy, long limit)
        {
            long sum = 0;
            for (var y = 0; y < ch; y += 2)
            {
                int sy = cy + y, ty = sy + dy;
                if (ty < 0 || ty >= h) { sum += 64L * (cw / 2 + 1); continue; }
                for (var x = 0; x < cw; x += 2)
                {
                    int sx = cx + x, tx = sx + dx;
                    sum += tx < 0 || tx >= w ? 64 : Math.Abs(from[sy * w + sx] - to[ty * w + tx]);
                }
                if (sum >= limit) return sum;
            }
            return sum;
        }
        var still = Cost(0, 0, long.MaxValue);
        if (still <= (cw / 2 + 1) * (ch / 2 + 1) * 2) return at; // hasn't moved
        const int reachY = 140, reachX = 40;
        (int dx, int dy) best = (0, 0); var bestCost = still;
        for (var dy = -reachY; dy <= reachY; dy += 2)
            for (var dx = -reachX; dx <= reachX; dx += 2)
            {
                var c = Cost(dx, dy, bestCost);
                if (c < bestCost) { bestCost = c; best = (dx, dy); }
            }
        var coarse = best;
        for (var dy = coarse.dy - 2; dy <= coarse.dy + 2; dy++)
            for (var dx = coarse.dx - 2; dx <= coarse.dx + 2; dx++)
            {
                var c = Cost(dx, dy, bestCost);
                if (c < bestCost) { bestCost = c; best = (dx, dy); }
            }
        return (at.X + best.dx, at.Y + best.dy);
    }

    /// <summary>Drops points that lie on the straight line between their neighbours, so a still box keeps only its ends.</summary>
    private static List<PathPoint> Simplify(List<PathPoint> path)
    {
        if (path.Count < 3) return path;
        var kept = new List<PathPoint> { path[0] };
        for (var i = 1; i < path.Count - 1; i++)
        {
            var (a, b, c) = (kept[^1], path[i], path[i + 1]);
            var f = (b.T - a.T) / (c.T - a.T);
            if (Math.Abs(a.X + (c.X - a.X) * f - b.X) > 0.0005 || Math.Abs(a.Y + (c.Y - a.Y) * f - b.Y) > 0.0005) kept.Add(b);
        }
        kept.Add(path[^1]);
        return kept;
    }
}
