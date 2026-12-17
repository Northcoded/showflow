using Showflow.Core;
using static Showflow.Media.FFmpeg;

namespace Showflow.Media;

/// <summary>Audio processing shared by preview and export.</summary>
internal static class AudioFilters
{
    private static string Track(AudioTrack t, RecordingProject p, TimeSpan from) => string.Join(",", new[]
    {
        "aresample=48000:async=1:first_pts=0", "aformat=sample_fmts=fltp:channel_layouts=stereo",
        t.OffsetMilliseconds > 0 ? $"adelay={t.OffsetMilliseconds}:all=1" : t.OffsetMilliseconds < 0 ? $"atrim=start={N(-t.OffsetMilliseconds / 1000.0)},asetpts=PTS-STARTPTS" : null,
        t.ReduceNoise ? "highpass=f=80,afftdn=nr=18:nf=-40:tn=1" : null,
        t.Normalize ? "dynaudnorm=f=250:g=15:p=0.9:m=12" : null,
        Math.Abs(t.Volume - 1) > 0.001 ? "volume=" + N(t.Volume) : null,
        // The old voice is silent where a sentence was spoken again. Computer sound carries on.
        t.Kind == AudioKind.System ? null : string.Join(",", Voiceovers.InFinishedVideo(p).Where(v => v.Take.End > from)
            .Select(v => $"volume=0:enable='between(t,{N(v.Take.Start - from)},{N(v.Take.End - from)})'")) is { Length: > 0 } mute ? mute : null
    }.OfType<string>());

    public static AudioTrack[] Audible(RecordingProject p) => p.AudioTracks.Where(t => !t.Muted && t.Volume > 0).ToArray();

    /// <summary>Mixes the project's audible tracks from one input into [label]; returns null when there is nothing to hear.</summary>
    /// <param name="from">Where in the recording the input starts, when it was opened part-way.</param>
    public static string? Mix(RecordingProject p, int input, string label, TimeSpan from = default)
    {
        var tracks = Audible(p);
        if (tracks.Length == 0) return null;
        var parts = tracks.Select((t, i) => $"[{input}:a:{t.StreamIndex}]{Track(t, p, from)}[{label}{i}]").ToList();
        parts.Add(string.Concat(tracks.Select((_, i) => $"[{label}{i}]")) +
                  (tracks.Length == 1 ? "anull" : $"amix=inputs={tracks.Length}:duration=longest:normalize=0,alimiter=limit=0.97:level=0") + $"[{label}]");
        return string.Join(";", parts);
    }

    public static string TakePath(string recording, VoiceoverEvent take) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(recording))!, Path.GetFileName(take.File));
    public static List<(VoiceoverEvent Take, TimeSpan At)> Takes(RecordingProject p, string recording) =>
        Voiceovers.InFinishedVideo(p).Where(t => File.Exists(TakePath(recording, t.Take))).ToList();

    /// <summary>Lays takes over [under], whose time zero is "start" in the finished video.</summary>
    public static string Overlay(IReadOnlyList<(VoiceoverEvent Take, TimeSpan At)> takes, string under, int firstInput, TimeSpan start, string label)
    {
        var parts = takes.Select((t, i) =>
        {
            var at = t.At - start;
            var place = at >= TimeSpan.Zero ? $"adelay={(long)at.TotalMilliseconds}:all=1" : $"atrim=start={N(-at)},asetpts=PTS-STARTPTS";
            return $"[{firstInput + i}:a:0]aresample=48000,aformat=sample_fmts=fltp:channel_layouts=stereo,volume={N(t.Take.Volume)},{place}[{label}v{i}]";
        }).ToList();
        parts.Add($"[{under}]{string.Concat(takes.Select((_, i) => $"[{label}v{i}]"))}amix=inputs={takes.Count + 1}:duration=first:normalize=0,alimiter=limit=0.97:level=0[{label}]");
        return string.Join(";", parts);
    }

    /// <summary>Changes speed without changing pitch; chained because one step is limited to 0.5–2 for best quality.</summary>
    public static string Tempo(double speed)
    {
        if (Math.Abs(speed - 1) < 0.001) return "anull";
        var steps = new List<string>();
        while (speed > 2) { steps.Add("atempo=2"); speed /= 2; }
        while (speed < 0.5) { steps.Add("atempo=0.5"); speed /= 0.5; }
        steps.Add("atempo=" + N(speed));
        return string.Join(",", steps);
    }
}
