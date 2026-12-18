using System.Net;
using System.Text;
using Showflow.Core;

namespace Showflow.Media;

/// <summary>Turns the markers of a walkthrough into a step-by-step guide with a screenshot for each step.</summary>
public static class GuideWriter
{
    /// <summary>Writes guide.md, guide.html and an images folder. All are plain files, meant to be edited.</summary>
    public static async Task<int> WriteAsync(RecordingProject p, string source, IReadOnlyList<CursorSample>? cursor, string folder, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var steps = p.Events.OfType<MarkerEvent>().Where(m => m.Kind is MarkerKind.Chapter or MarkerKind.Screenshot && !Timeline.IsRemoved(p, m.Start)).OrderBy(m => m.Start).ToList();
        if (steps.Count == 0) throw new MediaException("Add chapter markers first: each marker becomes one step of the guide.");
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
            await File.WriteAllBytesAsync(Path.Combine(folder, image), await Exporter.ScreenshotAsync(p, source, cursor, m.Start, ct: ct, plain: true), ct);
            var alt = m.Label.Replace("[", "").Replace("]", "");
            md.Append($"## {i + 1}. {m.Label}\n\n{(m.Notes is { Length: > 0 } ? m.Notes + "\n\n" : "")}![{alt}]({image})\n\n");
            html.Append($"<h2>{i + 1}. {E(m.Label)}</h2>{(m.Notes is { Length: > 0 } ? $"<p>{E(m.Notes).Replace("\n", "<br>")}</p>" : "")}<img src=\"{image}\" alt=\"{E(m.Label)}\">");
            progress?.Report((i + 1.0) / steps.Count);
        }
        await File.WriteAllTextAsync(Path.Combine(folder, "guide.md"), md.ToString(), ct);
        await File.WriteAllTextAsync(Path.Combine(folder, "guide.html"), html + "</html>", ct);
        return steps.Count;
    }
    private static string E(string s) => WebUtility.HtmlEncode(s);
}
