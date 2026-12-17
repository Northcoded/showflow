using System.Globalization;
using System.Text;

namespace Showflow.Core;

public readonly record struct SpokenWord(string Text, TimeSpan Start, TimeSpan End);

public static class Captions
{
    private const int MaxLetters = 84; // two comfortable lines
    private static readonly TimeSpan MaxLength = TimeSpan.FromSeconds(6), Pause = TimeSpan.FromSeconds(0.8);

    public static IEnumerable<CaptionEvent> Of(RecordingProject p) => p.Events.OfType<CaptionEvent>().OrderBy(c => c.Start);

    /// <summary>Groups words into captions that end at sentences and pauses where possible.</summary>
    public static List<CaptionEvent> FromWords(IEnumerable<SpokenWord> words)
    {
        var result = new List<CaptionEvent>(); var line = new List<SpokenWord>();
        int Letters() => line.Sum(w => w.Text.Length + 1);
        void Finish()
        {
            if (line.Count == 0) return;
            var end = line[^1].End > line[0].Start ? line[^1].End : line[0].Start + TimeSpan.FromSeconds(0.5);
            result.Add(new CaptionEvent { Start = line[0].Start, Duration = end - line[0].Start, Text = string.Join(" ", line.Select(w => w.Text)) });
            line.Clear();
        }
        foreach (var raw in words)
        {
            var w = raw with { Text = raw.Text.Trim() };
            if (w.Text.Length == 0) continue;
            if (line.Count > 0 && w.Start - line[^1].End > Pause) Finish();
            else if (line.Count > 0 && (w.End - line[0].Start > MaxLength || Letters() + w.Text.Length > MaxLetters))
            {
                // Too long: break after the last comma if there is one in a sensible place, else right here.
                var comma = line.FindLastIndex(x => x.Text[^1] is ',' or ';' or ':') + 1;
                var rest = comma > line.Count / 3 ? line.GetRange(comma, line.Count - comma) : [];
                line.RemoveRange(line.Count - rest.Count, rest.Count);
                Finish();
                line.AddRange(rest);
            }
            line.Add(w);
            if (w.Text[^1] is '.' or '?' or '!' or '…' && Letters() > 12) Finish();
            else if (w.Text[^1] is ',' or ';' or ':' && Letters() > MaxLetters * 0.65) Finish();
        }
        Finish();
        // Captions never overlap, whatever the recogniser said.
        for (var i = 0; i + 1 < result.Count; i++)
            if (result[i].End > result[i + 1].Start && result[i + 1].Start > result[i].Start) result[i] = result[i] with { Duration = result[i + 1].Start - result[i].Start };
        return result;
    }

    /// <summary>Everything said in a stretch of the recording, without the parts that were cut.</summary>
    public static string Said(RecordingProject p, TimeSpan from, TimeSpan to) => string.Join(" ", Of(p)
        .Where(c => c.Start + c.Duration / 2 is var mid && mid >= from && mid < to && !Timeline.IsRemoved(p, mid)).Select(c => c.Text.ReplaceLineEndings(" ").Trim()));

    /// <summary>What was said from a marker up to the next one.</summary>
    public static string SaidAt(RecordingProject p, MarkerEvent m)
    {
        var next = p.Events.OfType<MarkerEvent>().Where(x => x.Start > m.Start && x.Kind is MarkerKind.Chapter or MarkerKind.Screenshot).Select(x => x.Start).DefaultIfEmpty(p.Duration).Min();
        return Said(p, m.Start, next);
    }

    /// <summary>Captions at their times in the finished video: cuts removed, speeds applied.</summary>
    public static IReadOnlyList<(TimeSpan Start, TimeSpan End, string Text)> InFinishedVideo(RecordingProject p)
    {
        var result = new List<(TimeSpan Start, TimeSpan End, string Text)>(); var at = TimeSpan.Zero;
        var captions = Of(p).Where(c => !string.IsNullOrWhiteSpace(c.Text)).ToList();
        foreach (var clip in Timeline.Kept(p))
        {
            foreach (var c in captions)
            {
                var from = c.Start > clip.Start ? c.Start : clip.Start; var to = c.End < clip.End ? c.End : clip.End;
                if ((to - from).TotalSeconds < 0.05) continue;
                TimeSpan start = at + (from - clip.Start) / clip.Speed, end = at + (to - clip.Start) / clip.Speed;
                if (result.Count > 0 && result[^1].Text == c.Text && (start - result[^1].End).Duration().TotalSeconds < 0.05) result[^1] = result[^1] with { End = end };
                else result.Add((start, end, c.Text));
            }
            at += clip.OutputLength;
        }
        return result;
    }

    public static string ToSrt(RecordingProject p)
    {
        var text = new StringBuilder(); var n = 0;
        static string T(TimeSpan t) => string.Create(CultureInfo.InvariantCulture, $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00},{t.Milliseconds:000}");
        foreach (var (start, end, s) in InFinishedVideo(p))
            text.Append($"{++n}\n{T(start)} --> {T(end)}\n{string.Join("\n", s.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))}\n\n");
        return text.ToString();
    }
}
