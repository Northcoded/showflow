using Showflow.Core;
using static Showflow.Media.FFmpeg;

namespace Showflow.Media;

/// <summary>Audio processing shared by preview and export.</summary>
internal static class AudioFilters
{
    private static string Track(AudioTrack t) => string.Join(",", new[]
    {
        "aresample=48000:async=1:first_pts=0", "aformat=sample_fmts=fltp:channel_layouts=stereo",
        t.OffsetMilliseconds > 0 ? $"adelay={t.OffsetMilliseconds}:all=1" : t.OffsetMilliseconds < 0 ? $"atrim=start={N(-t.OffsetMilliseconds / 1000.0)},asetpts=PTS-STARTPTS" : null,
        t.ReduceNoise ? "highpass=f=80,afftdn=nr=18:nf=-40:tn=1" : null,
        t.Normalize ? "dynaudnorm=f=250:g=15:p=0.9:m=12" : null,
        Math.Abs(t.Volume - 1) > 0.001 ? "volume=" + N(t.Volume) : null
    }.OfType<string>());

    public static AudioTrack[] Audible(RecordingProject p) => p.AudioTracks.Where(t => !t.Muted && t.Volume > 0).ToArray();

    /// <summary>Mixes the project's audible tracks from one input into [label]; returns null when there is nothing to hear.</summary>
    public static string? Mix(RecordingProject p, int input, string label)
    {
        var tracks = Audible(p);
        if (tracks.Length == 0) return null;
        var parts = tracks.Select((t, i) => $"[{input}:a:{t.StreamIndex}]{Track(t)}[{label}{i}]").ToList();
        parts.Add(string.Concat(tracks.Select((_, i) => $"[{label}{i}]")) +
                  (tracks.Length == 1 ? "anull" : $"amix=inputs={tracks.Length}:duration=longest:normalize=0,alimiter=limit=0.97:level=0") + $"[{label}]");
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
