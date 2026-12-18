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
        var segment = new List<byte[]>(); var segmentStart = 0; // frames since the last anchor, followed back from the next
        var unsure = new (double W, double H)[count];
        byte[]? previous = null; (double X, double Y) at = default;
        for (var k = 0; k < count; k++)
        {
            var frame = new byte[w * h];
            if (!await ReadAll(stream, frame, ct)) { count = k; break; }
            if (k < first) { before.Add(frame); continue; }
            var anchored = fixedAt.TryGetValue(k, out var known);
            at = anchored ? known : previous is null ? at : Match(previous, frame, w, h, at, bw, bh);
            points[k] = at; previous = frame;
            if (k == first)
            {
                var back = at; var later = frame;
                for (var j = before.Count - 1; j >= 0; j--) { back = Match(later, before[j], w, h, back, bw, bh); points[j] = back; later = before[j]; }
                before.Clear(); segment = [frame]; segmentStart = k;
                continue;
            }
            segment.Add(frame);
            if (anchored && segment.Count > 2)
            {
                // Followed back from this sighting too; where the two ways disagree, cover both.
                var back = known;
                for (var j = segment.Count - 2; j >= 1; j--)
                {
                    back = Match(segment[j + 1], segment[j], w, h, back, bw, bh);
                    var k2 = segmentStart + j;
                    if (points[k2] is var (fx, fy) && (Math.Abs(fx - back.X) > bw * 0.25 || Math.Abs(fy - back.Y) > bh * 0.5))
                    {
                        double ux = Math.Min(fx, back.X), uy = Math.Min(fy, back.Y);
                        points[k2] = (ux, uy);
                        unsure[k2] = (Math.Abs(fx - back.X) + bw, Math.Abs(fy - back.Y) + bh);
                    }
                }
            }
            if (anchored || segment.Count > 120) { segment = [frame]; segmentStart = k; } // a long stretch unseen: forwards only
        }
        try { ff.Kill(); } catch (InvalidOperationException) { }
        var path = new List<PathPoint>();
        for (var k = 0; k < count; k++)
            if (points[k] is var (x, y))
                path.Add(new PathPoint((from + TimeSpan.FromSeconds(k / Rate)).TotalSeconds, x / w, y / h, unsure[k].W / w, unsure[k].H / h));
        return Simplify(path);
    }

    private static async Task<bool> ReadAll(Stream s, byte[] buffer, CancellationToken ct)
    {
        var done = 0;
        while (done < buffer.Length) { var n = await s.ReadAsync(buffer.AsMemory(done), ct); if (n == 0) return false; done += n; }
        return true;
    }

    /// <summary>
    /// Where the box at <paramref name="at"/> in one frame went in the next. Compares outlines rather than colours, so
    /// selecting the text (a highlight behind it) doesn't throw it off, and compares the box with some of the page round
    /// it, so a line of text isn't mistaken for a similar one. A wheel scroll can jump a third of the screen in a tenth of
    /// a second, so the first search covers half the picture up and down at quarter size, then it's refined at half size.
    /// </summary>
    internal static (double X, double Y) Match(byte[] from, byte[] to, int w, int h, (double X, double Y) at, int bw, int bh)
    {
        var a = Edges(from, w, h); var b = Edges(to, w, h);
        int mx = Math.Max(bh, 4), my = Math.Max(bh * 2, 6);
        int x0 = (int)Math.Round(at.X) - mx, y0 = (int)Math.Round(at.Y) - my;
        int cx = Math.Max(0, x0), cy = Math.Max(0, y0), cw = Math.Min(w, x0 + bw + 2 * mx) - cx, ch = Math.Min(h, y0 + bh + 2 * my) - cy;
        if (cw < 8 || ch < 6) return at;
        long Cost(byte[] f, byte[] g, int fw, int fh, int sx0, int sy0, int sw, int sh, int dx, int dy, int step, long limit)
        {
            long sum = 0;
            for (var y = 0; y < sh; y += step)
            {
                int sy = sy0 + y, ty = sy + dy;
                if (ty < 0 || ty >= fh) { sum += 40L * (sw / step + 1); if (sum >= limit) return sum; continue; }
                for (var x = 0; x < sw; x += step)
                {
                    int sx = sx0 + x, tx = sx + dx;
                    sum += tx < 0 || tx >= fw ? 40 : Math.Abs(f[sy * fw + sx] - g[ty * fw + tx]);
                }
                if (sum >= limit) return sum;
            }
            return sum;
        }
        var still = Cost(a, b, w, h, cx, cy, cw, ch, 0, 0, 2, long.MaxValue);
        if (still <= (cw / 2 + 1) * (ch / 2 + 1) * 3) return at; // hasn't moved

        // Every other row and column, within half the picture up or down; then every pixel close by.
        (int dx, int dy) best = (0, 0); var bestCost = still;
        int reachY = h / 2, reachX = Math.Max(8, w / 40);
        for (var dy = -reachY; dy <= reachY; dy += 2)
            for (var dx = -reachX; dx <= reachX; dx += 4)
            {
                var c = Cost(a, b, w, h, cx, cy, cw, ch, dx, dy, 2, bestCost);
                if (c < bestCost || c == bestCost && Math.Abs(dy) < Math.Abs(best.dy)) { bestCost = c; best = (dx, dy); }
            }
        var coarse = best; bestCost = long.MaxValue;
        for (var dy = coarse.dy - 2; dy <= coarse.dy + 2; dy++)
            for (var dx = coarse.dx - 3; dx <= coarse.dx + 3; dx++)
            {
                var c = Cost(a, b, w, h, cx, cy, cw, ch, dx, dy, 1, bestCost);
                if (c < bestCost) { bestCost = c; best = (dx, dy); }
            }
        return (at.X + best.dx, at.Y + best.dy);
    }

    /// <summary>How sharply brightness changes at each point: the outlines of letters, whatever colour is behind them.</summary>
    internal static byte[] Edges(byte[] g, int w, int h)
    {
        var e = new byte[g.Length];
        for (var y = 0; y < h - 1; y++)
            for (var x = 0; x < w - 1; x++)
            {
                var i = y * w + x;
                e[i] = (byte)Math.Min(255, Math.Abs(g[i + 1] - g[i]) + Math.Abs(g[i + w] - g[i]));
            }
        return e;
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
            if (Math.Abs(a.X + (c.X - a.X) * f - b.X) > 0.0005 || Math.Abs(a.Y + (c.Y - a.Y) * f - b.Y) > 0.0005 || b.W > 0 || b.H > 0 || a.W > 0 || c.W > 0) kept.Add(b);
        }
        kept.Add(path[^1]);
        return kept;
    }
}
