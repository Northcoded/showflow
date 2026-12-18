namespace Showflow.Core;

/// <summary>
/// Where the recording sits in the finished video when it has a background, and how big the video is.
/// Plain projects are unchanged: the recording fills the whole picture.
/// </summary>
public static class Framing
{
    public readonly record struct Box(double X, double Y, double Width, double Height)
    {
        public double Right => X + Width;
        public double Bottom => Y + Height;
    }

    /// <summary>Built-in wallpapers: gradients drawn by Showflow, so there are no image files or licences.</summary>
    public static readonly (string Name, string[] Colors)[] Wallpapers =
    [
        ("Graphite", ["#2A2A30", "#0E0E10"]), ("Dusk", ["#312E81", "#7C3AED", "#F472B6"]), ("Ocean", ["#0EA5E9", "#1E3A8A"]),
        ("Forest", ["#065F46", "#34D399"]), ("Sunset", ["#F97316", "#DB2777"]), ("Sky", ["#BAE6FD", "#E0E7FF"]), ("Sand", ["#FDE68A", "#FCA5A5"]),
    ];

    public static double Ratio(AspectRatio a, double recording) => a switch
    {
        AspectRatio.Wide => 16 / 9.0, AspectRatio.Square => 1, AspectRatio.Tall => 9 / 16.0, AspectRatio.Portrait => 4 / 5.0, _ => recording,
    };

    /// <summary>The finished video's size for a given height. Sizes are even, as video needs.</summary>
    public static (int Width, int Height) Size(RecordingProject p, int height)
    {
        var ratio = Ratio(p.Frame.Aspect, p.Height > 0 ? (double)p.Width / p.Height : 16 / 9.0);
        var h = Math.Max(2, height & ~1);
        var w = Math.Max(2, (int)Math.Round(h * ratio) & ~1);
        return (w, h);
    }

    /// <summary>Where the recording goes inside a finished picture of this size.</summary>
    public static Box Content(RecordingProject p, double width, double height)
    {
        if (p.Frame.IsPlain || p.Width <= 0 || p.Height <= 0) return new(0, 0, width, height);
        var pad = p.Frame.Backdrop == Backdrop.None ? 0 : Math.Clamp(p.Frame.Padding, 0, 0.3) * Math.Min(width, height);
        double aw = Math.Max(1, width - 2 * pad), ah = Math.Max(1, height - 2 * pad);
        var s = Math.Min(aw / p.Width, ah / p.Height);
        double w = p.Width * s, h = p.Height * s;
        return new((width - w) / 2, (height - h) / 2, w, h);
    }

    /// <summary>
    /// How far a zoom can go before it runs out of recorded pixels in a video of this height: a 4K recording in a
    /// 1080p video is sharp up to 2×; a 1080p recording only at 1×. Beyond this every zoom has to enlarge, so it gets softer.
    /// </summary>
    public static double SharpZoom(RecordingProject p, int videoHeight = 1080)
    {
        if (p.Height <= 0) return 1;
        var (w, h) = Size(p, videoHeight);
        return Math.Max(1, p.Height / Content(p, w, h).Height);
    }
}
