namespace Showflow.Core;

public static class Voiceovers
{
    /// <summary>
    /// Puts a new take over a stretch of the recording, replacing any earlier take there. If the take is longer than
    /// the original sentence the picture is slowed down to match, so it never talks over the next one.
    /// </summary>
    public static RecordingProject Add(RecordingProject p, VoiceoverEvent take)
    {
        foreach (var old in p.Events.OfType<VoiceoverEvent>().Where(v => v.Start < take.End && take.Start < v.End).ToList()) p = Remove(p, old.Id);
        var room = Timeline.ToOutput(p, take.End) - Timeline.ToOutput(p, take.Start);
        if (room > TimeSpan.Zero && take.TakeLength > room + TimeSpan.FromSeconds(0.05))
        {
            p = Timeline.SetSpeed(p, take.Start, take.End, take.Duration / take.TakeLength);
            take = take with { SlowedPicture = true };
        }
        return p with { Events = [.. p.Events, take] };
    }

    public static RecordingProject Remove(RecordingProject p, Guid id)
    {
        if (p.Events.OfType<VoiceoverEvent>().FirstOrDefault(v => v.Id == id) is not { } v) return p;
        if (v.SlowedPicture) p = Timeline.SetSpeed(p, v.Start, v.End, 1);
        return p with { Events = p.Events.Where(e => e.Id != id).ToList() };
    }

    /// <summary>Takes that can be heard, with their start in the finished video.</summary>
    public static IReadOnlyList<(VoiceoverEvent Take, TimeSpan At)> InFinishedVideo(RecordingProject p) => p.Events.OfType<VoiceoverEvent>()
        .Where(v => !Timeline.IsRemoved(p, v.Start + v.Duration / 2)).OrderBy(v => v.Start).Select(v => (v, Timeline.ToOutput(p, v.Start))).ToList();
}
