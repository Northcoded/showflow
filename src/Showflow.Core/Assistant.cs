using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Showflow.Core;

/// <summary>What the assistant came back with. Anything it was not asked for, or got wrong, is null or empty.</summary>
public sealed record Suggestions(string? Title, string? Summary, List<Suggestions.Chapter> Chapters)
{
    public sealed record Chapter(TimeSpan Start, string Title, string? Steps);
}

/// <summary>What to ask the assistant for.</summary>
public sealed record Request(bool Title = true, bool Summary = true, bool Chapters = true)
{
    public bool Any => Title || Summary || Chapters;
}

/// <summary>
/// Writes titles, chapters and summaries from the transcript with a language model the user runs themselves.
/// Only words go to the model: never the picture, the sound or any file. This class builds the request and reads
/// the answer; sending it is someone else's job.
/// </summary>
public static partial class Assistant
{
    /// <summary>
    /// A line of the transcript as the model sees it. The model points at line numbers rather than times, because
    /// small models make up times but copy numbers well.
    /// </summary>
    public readonly record struct Line(int Number, TimeSpan Start, string Text);

    /// <summary>About 5,000 words: fits a modest 8k context with room for the answer.</summary>
    public const int MaxLetters = 24_000;

    /// <summary>What was said in the finished video, without the parts that were cut.</summary>
    public static List<Line> Lines(RecordingProject p, int maxLetters = MaxLetters)
    {
        var said = Captions.Of(p).Where(c => !Timeline.IsRemoved(p, c.Start + c.Duration / 2))
            .Select(c => (c.Start, Text: Regex.Replace(c.Text, @"\s+", " ").Trim())).Where(c => c.Text.Length > 0).ToList();
        // A long video: join neighbouring lines so there are fewer numbers, then shorten each evenly.
        var per = Math.Max(1, (int)Math.Ceiling(said.Count / 400.0));
        var joined = said.Chunk(per).Select(g => (g[0].Start, Text: string.Join(" ", g.Select(x => x.Text)))).ToList();
        var total = joined.Sum(x => x.Text.Length);
        if (total > maxLetters)
        {
            var keep = (double)maxLetters / total;
            joined = joined.Select(x => (x.Start, Text: Shorten(x.Text, Math.Max(20, (int)(x.Text.Length * keep))))).ToList();
        }
        return joined.Select((x, i) => new Line(i + 1, x.Start, x.Text)).ToList();
    }

    private static string Shorten(string s, int letters)
    {
        if (s.Length <= letters) return s;
        var cut = s.LastIndexOf(' ', letters);
        return s[..(cut > letters / 2 ? cut : letters)] + "…";
    }

    /// <summary>A sensible number of chapters for a video of this length: about one a minute, two to ten.</summary>
    public static (int Fewest, int Most) ChapterCount(TimeSpan length)
    {
        var most = Math.Clamp((int)Math.Round(length.TotalMinutes * 1.2), 2, 10);
        return (Math.Min(2, most), most);
    }

    public const string Instructions =
        "You help a consultant who records screen walkthroughs of business software for clients and colleagues. " +
        "You only see what was said, not the screen. Write in plain, friendly English, in the same voice as the speaker. " +
        "Never invent buttons, menus, names or facts that the transcript does not mention. Reply with JSON only.";

    public static string Prompt(RecordingProject p, IReadOnlyList<Line> lines, Request want)
    {
        var length = Timeline.OutputDuration(p);
        var (fewest, most) = ChapterCount(length);
        var b = new StringBuilder();
        b.Append($"Here is the transcript of a walkthrough video, {Minutes(length)} long");
        if (!string.IsNullOrWhiteSpace(p.Client)) b.Append($", made for {p.Client.Trim()}");
        b.Append(". Each line starts with its line number.\n\n");
        foreach (var l in lines) b.Append(l.Number).Append(". ").Append(l.Text).Append('\n');
        b.Append("\nWrite a JSON object with these fields:\n");
        if (want.Title) b.Append("- \"title\": a short title for the video, at most 8 words, that says what the viewer will learn to do. No quotes, no full stop.\n");
        if (want.Summary) b.Append("- \"summary\": two to four sentences telling a viewer what the video shows and why it helps, for the video's description.\n");
        if (want.Chapters)
            b.Append($"- \"chapters\": {(fewest == most ? $"{most}" : $"{fewest} to {most}")} chapters in the order they happen, each starting where the speaker moves on to a new task. " +
                "Each chapter has \"line\" (the number of the line where it starts; the first chapter starts at line 1), " +
                "\"title\" (2 to 6 words, starting with a verb where it reads naturally, like \"Create the invoice\"), " +
                "and \"steps\" (one or two sentences telling a reader what to do in that part, for a written step-by-step guide).\n");
        return b.ToString();
    }

    private static string Minutes(TimeSpan t) => t.TotalSeconds < 90 ? $"{Math.Max(1, Math.Round(t.TotalSeconds))} seconds" : $"{Math.Round(t.TotalMinutes)} minutes";

    /// <summary>A JSON schema for the reply, which Ollama uses to keep the model to the right shape.</summary>
    public static JsonObject Schema(Request want)
    {
        var props = new JsonObject(); var required = new JsonArray();
        void Add(string name, JsonNode type) { props[name] = type; required.Add(name); }
        if (want.Title) Add("title", new JsonObject { ["type"] = "string" });
        if (want.Summary) Add("summary", new JsonObject { ["type"] = "string" });
        if (want.Chapters)
            Add("chapters", new JsonObject
            {
                ["type"] = "array",
                ["items"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject { ["line"] = new JsonObject { ["type"] = "integer" }, ["title"] = new JsonObject { ["type"] = "string" }, ["steps"] = new JsonObject { ["type"] = "string" } },
                    ["required"] = new JsonArray("line", "title", "steps"),
                },
            });
        return new JsonObject { ["type"] = "object", ["properties"] = props, ["required"] = required };
    }

    /// <summary>
    /// Reads the model's reply. Models wander, so this is forgiving: it finds the JSON inside other text, ignores
    /// chapters that point at lines that do not exist, and puts chapters in order without duplicates.
    /// </summary>
    public static Suggestions Read(string reply, IReadOnlyList<Line> lines, Request want)
    {
        reply = ThinkingRegex().Replace(reply, "");
        var start = reply.IndexOf('{'); var end = reply.LastIndexOf('}');
        if (start < 0 || end <= start) throw new FormatException("The model did not answer with any suggestions. Try again, or pick a bigger model.");
        JsonNode? root;
        try { root = JsonNode.Parse(reply[start..(end + 1)]); }
        catch (JsonException) { throw new FormatException("The model's answer was cut off or garbled. Try again, or pick a bigger model."); }
        if (root is not JsonObject o) throw new FormatException("The model did not answer with any suggestions.");

        string? Text(JsonNode? n, int most)
        {
            var s = n is JsonValue v && v.TryGetValue<string>(out var x) ? Regex.Replace(x, @"\s+", " ").Trim() : null;
            if (string.IsNullOrEmpty(s)) return null;
            return s.Length > most ? Shorten(s, most) : s;
        }
        var title = want.Title ? Text(o["title"], 80)?.Trim('"', '\'', '“', '”', '.', ' ') : null;
        var summary = want.Summary ? Text(o["summary"], 1200) : null;

        var chapters = new List<Suggestions.Chapter>();
        if (want.Chapters && o["chapters"] is JsonArray list && lines.Count > 0)
        {
            var byNumber = lines.ToDictionary(l => l.Number);
            foreach (var item in list.OfType<JsonObject>())
            {
                var n = item["line"] switch
                {
                    JsonValue v when v.TryGetValue<int>(out var i) => i,
                    JsonValue v when v.TryGetValue<double>(out var d) => (int)Math.Round(d),
                    JsonValue v when v.TryGetValue<string>(out var s) && int.TryParse(s.Trim().TrimEnd('.'), out var i) => i,
                    _ => -1,
                };
                if (!byNumber.TryGetValue(n, out var line) || Text(item["title"], 60)?.Trim('"', '.', ' ') is not { Length: > 0 } name) continue;
                chapters.Add(new(line.Start, name, Text(item["steps"], 400)));
            }
            chapters = chapters.GroupBy(c => c.Start).Select(g => g.First()).OrderBy(c => c.Start).ToList();
            // The first chapter starts at the very beginning, so the whole video is covered.
            if (chapters.Count > 0 && chapters[0].Start != lines[0].Start && chapters[0].Start - lines[0].Start < TimeSpan.FromSeconds(20))
                chapters[0] = chapters[0] with { Start = lines[0].Start };
        }
        if (title is null && summary is null && chapters.Count == 0) throw new FormatException("The model's answer had nothing usable in it. Try again, or pick a bigger model.");
        return new(title, summary, chapters);
    }

    /// <summary>
    /// Puts suggestions into the project as one edit. Chapters it suggested before are replaced; your own markers
    /// are kept, and a suggested chapter right next to one of yours is left out.
    /// </summary>
    public static RecordingProject Apply(RecordingProject p, Suggestions s)
    {
        var q = p;
        if (s.Title is { Length: > 0 }) q = q with { Title = s.Title };
        if (s.Summary is { Length: > 0 }) q = q with { Summary = s.Summary };
        if (s.Chapters.Count > 0)
        {
            var kept = q.Events.Where(e => e is not MarkerEvent { Suggested: true }).ToList();
            var mine = kept.OfType<MarkerEvent>().Where(m => m.Kind == MarkerKind.Chapter).Select(m => m.Start).ToList();
            var added = s.Chapters.Where(c => mine.All(t => (t - c.Start).Duration() > TimeSpan.FromSeconds(3)))
                .Select(c => new MarkerEvent { Start = c.Start, Label = c.Title, Notes = c.Steps, Kind = MarkerKind.Chapter, Suggested = true });
            q = q with { Events = [.. kept, .. added] };
        }
        return q;
    }

    [GeneratedRegex(@"<think>.*?</think>", RegexOptions.Singleline)]
    private static partial Regex ThinkingRegex();
}
