namespace Showflow.Core;

/// <summary>Non-destructive cutting. Clips always cover the whole recording in order; cuts only mark them.</summary>
public static class Timeline
{
    public static readonly TimeSpan MinimumClip = TimeSpan.FromMilliseconds(100);

    public static IReadOnlyList<Clip> ClipsOf(RecordingProject p)
    {
        if (p.Clips.Count == 0) return [new Clip(TimeSpan.Zero, p.Duration)];
        return p.Clips;
    }
    public static IEnumerable<Clip> Kept(RecordingProject p) => ClipsOf(p).Where(c => !c.Removed && c.Length > TimeSpan.Zero);
    public static TimeSpan OutputDuration(RecordingProject p) =>
        Kept(p).Aggregate(TimeSpan.Zero, (sum, c) => sum + c.OutputLength);

    public static int IndexAt(RecordingProject p, TimeSpan t)
    {
        var clips = ClipsOf(p);
        for (var i = 0; i < clips.Count; i++) if (t < clips[i].End) return i;
        return clips.Count - 1;
    }

    public static RecordingProject Split(RecordingProject p, TimeSpan t)
    {
        var clips = ClipsOf(p).ToList();
        var i = IndexAt(p, t);
        var c = clips[i];
        if (t - c.Start < MinimumClip || c.End - t < MinimumClip) return p;
        clips[i] = c with { End = t };
        clips.Insert(i + 1, c with { Start = t });
        return p with { Clips = clips };
    }

    public static RecordingProject Update(RecordingProject p, int index, Func<Clip, Clip> change)
    {
        var clips = ClipsOf(p).ToList();
        if (index < 0 || index >= clips.Count) return p;
        var changed = change(clips[index]);
        clips[index] = changed with { Speed = Math.Clamp(changed.Speed, 0.25, 8) };
        // Something must be left to export.
        return clips.All(c => c.Removed) ? p : p with { Clips = clips };
    }

    /// <summary>Cuts a range out; everything in it can be restored later.</summary>
    public static RecordingProject RemoveRange(RecordingProject p, TimeSpan from, TimeSpan to)
    {
        if (to <= from) return p;
        var q = Split(Split(p, from), to);
        var clips = ClipsOf(q).Select(c =>
            c.Start + c.Length / 2 is var mid && mid >= from && mid < to ? c with { Removed = true } : c).ToList();
        return clips.All(c => c.Removed) ? p : q with { Clips = clips };
    }
    /// <summary>Puts back whatever was cut inside a range, and nothing outside it.</summary>
    public static RecordingProject RestoreRange(RecordingProject p, TimeSpan from, TimeSpan to)
    {
        if (to <= from) return p;
        var q = Split(Split(p, from), to);
        return q with { Clips = ClipsOf(q).Select(c => c.Start + c.Length / 2 is var mid && mid >= from && mid < to ? c with { Removed = false } : c).ToList() };
    }
    /// <summary>Plays a stretch of the recording faster or slower.</summary>
    public static RecordingProject SetSpeed(RecordingProject p, TimeSpan from, TimeSpan to, double speed)
    {
        if (to <= from) return p;
        var q = Split(Split(p, from), to);
        return q with { Clips = ClipsOf(q).Select(c => c.Start + c.Length / 2 is var mid && mid >= from && mid < to ? c with { Speed = Math.Clamp(speed, 0.25, 8) } : c).ToList() };
    }
    public static RecordingProject TrimStart(RecordingProject p, TimeSpan t) => RemoveRange(p, TimeSpan.Zero, t);
    public static RecordingProject TrimEnd(RecordingProject p, TimeSpan t) => RemoveRange(p, t, p.Duration);

    /// <summary>Where a moment of the recording lands in the finished video; a removed moment maps to the cut.</summary>
    public static TimeSpan ToOutput(RecordingProject p, TimeSpan source)
    {
        var at = TimeSpan.Zero;
        foreach (var c in ClipsOf(p))
        {
            if (source < c.Start) break;
            if (source < c.End) return c.Removed ? at : at + (source - c.Start) / c.Speed;
            at += c.OutputLength;
        }
        return at;
    }
    public static bool IsRemoved(RecordingProject p, TimeSpan t) => ClipsOf(p)[IndexAt(p, t)].Removed;
}
