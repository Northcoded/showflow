using System.Net;
using System.Text;
using Showflow.Core;

namespace Showflow.Media;

/// <summary>
/// Turns the markers of a walkthrough into a step-by-step guide with a screenshot for each step. Numbered steps on the
/// picture become a numbered list under their chapter, matching the numbers in its screenshot. Without markers, each
/// numbered step becomes a section of its own.
/// </summary>
public static class GuideWriter
{
    /// <summary>Writes guide.md, guide.html and an images folder. All are plain files, meant to be edited.</summary>
    public static async Task<int> WriteAsync(RecordingProject p, string source, IReadOnlyList<CursorSample>? cursor, string folder, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var numbered = p.Events.OfType<AnnotationEvent>().Where(a => a.Shape == AnnotationShape.Step && !Timeline.IsRemoved(p, a.Start)).OrderBy(a => Steps.Number(p.Events, a)).ToList();
        var steps = p.Events.OfType<MarkerEvent>().Where(m => m.Kind is MarkerKind.Chapter or MarkerKind.Screenshot && !Timeline.IsRemoved(p, m.Start)).OrderBy(m => m.Start).ToList();
        if (steps.Count == 0)
            steps = numbered.Select(a => new MarkerEvent { Start = a.Start, Label = Steps.Label(a) ?? $"Step {Steps.Number(p.Events, a)}" }).ToList();
        if (steps.Count == 0) throw new MediaException("Add chapter markers or numbered steps first: each becomes a section of the guide.");
        var fromSteps = !p.Events.OfType<MarkerEvent>().Any(m => m.Kind is MarkerKind.Chapter or MarkerKind.Screenshot && !Timeline.IsRemoved(p, m.Start));
        Directory.CreateDirectory(Path.Combine(folder, "images"));
        var md = new StringBuilder($"# {p.Title}\n\n{(p.Summary is { Length: > 0 } ? p.Summary + "\n\n" : "")}");
        var html = new StringBuilder($"<!doctype html><html lang=\"en\"><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width\"><title>{E(p.Title)}</title>" +
            "<style>body{font:16px/1.55 system-ui,sans-serif;max-width:860px;margin:40px auto;padding:0 20px;color:#1c1d23}img{max-width:100%;border:1px solid #ccc;border-radius:6px}h2{margin-top:2em}@media print{h2{break-after:avoid}img{break-inside:avoid}}</style>" +
            $"<h1>{E(p.Title)}</h1>{(p.Summary is { Length: > 0 } ? $"<p>{E(p.Summary)}</p>" : "")}");
        for (var i = 0; i < steps.Count; i++)
        {
            var m = steps[i];
            if (string.IsNullOrWhiteSpace(m.Notes)) m = m with { Notes = Captions.SaidAt(p, m) }; // no written notes: use what was said
            var image = $"images/step-{i + 1:00}.png";
            var end = i + 1 < steps.Count ? steps[i + 1].Start : TimeSpan.MaxValue;
            var inside = fromSteps ? [] : numbered.Where(a => a.Start >= m.Start && a.Start < end).ToList();
            var at = fromSteps ? m.Start + TimeSpan.FromSeconds(0.3) : Moment(m.Start, inside);
            await File.WriteAllBytesAsync(Path.Combine(folder, image), await Exporter.ScreenshotAsync(p, source, cursor, at, ct: ct, plain: true), ct);
            var alt = m.Label.Replace("[", "").Replace("]", "");
            var list = inside.Select(a => (Number: Steps.Number(p.Events, a), Label: Steps.Label(a))).Where(x => x.Label is not null).ToList();
            md.Append($"## {i + 1}. {m.Label}\n\n{(m.Notes is { Length: > 0 } ? m.Notes + "\n\n" : "")}");
            foreach (var (n, label) in list) md.Append($"{n}. {label}\n");
            if (list.Count > 0) md.Append('\n');
            md.Append($"![{alt}]({image})\n\n");
            html.Append($"<h2>{i + 1}. {E(m.Label)}</h2>{(m.Notes is { Length: > 0 } ? $"<p>{E(m.Notes).Replace("\n", "<br>")}</p>" : "")}");
            if (list.Count > 0) html.Append("<ol>").Append(string.Concat(list.Select(x => $"<li value=\"{x.Number}\">{E(x.Label!)}</li>"))).Append("</ol>");
            html.Append($"<img src=\"{image}\" alt=\"{E(m.Label)}\">");
            progress?.Report((i + 1.0) / steps.Count);
        }
        await File.WriteAllTextAsync(Path.Combine(folder, "guide.md"), md.ToString(), ct);
        await File.WriteAllTextAsync(Path.Combine(folder, "guide.html"), html + "</html>", ct);
        return steps.Count;
    }
    /// <summary>When a chapter's screenshot shows the most of its numbered steps at once; its start when it has none.</summary>
    private static TimeSpan Moment(TimeSpan start, List<AnnotationEvent> inside)
    {
        if (inside.Count == 0) return start;
        return inside.Select(a => a.Start + TimeSpan.FromSeconds(0.3)).OrderByDescending(t => inside.Count(a => a.IsActiveAt(t))).ThenBy(t => t).First();
    }

    private static string E(string s) => WebUtility.HtmlEncode(s);
}
