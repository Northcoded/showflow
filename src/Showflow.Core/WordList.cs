using System.Text.RegularExpressions;

namespace Showflow.Core;

/// <summary>
/// Names that speech recognition should know. One per line: "Zoho Deluge" fixes spelling and capitals,
/// "soho = Zoho" replaces something that is regularly misheard.
/// </summary>
public sealed class WordList
{
    private readonly List<(Regex Heard, string Right)> _rules = [];
    public IReadOnlyList<string> Terms { get; }

    public WordList(string? text, params string?[] extra)
    {
        var terms = new List<string>();
        foreach (var line in (text ?? "").Split('\n').Concat(extra.OfType<string>()).Select(l => l.Trim()).Where(l => l.Length > 1))
        {
            var parts = line.Split('=', 2, StringSplitOptions.TrimEntries);
            var right = parts[^1];
            if (right.Length == 0 || parts[0].Length == 0) continue;
            if (!terms.Contains(right)) terms.Add(right);
            // Spaces and hyphens are optional, so "show flow" and "Show-Flow" both become "Showflow" when it is listed as "show flow = Showflow".
            foreach (var heard in parts.Distinct())
            {
                var pattern = string.Join(@"[\s-]*", heard.Split([' ', '-'], StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape));
                if (pattern.Length > 0) _rules.Add((new Regex($@"(?<![\p{{L}}\p{{N}}]){pattern}(?![\p{{L}}\p{{N}}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), right));
            }
        }
        Terms = terms;
    }

    /// <summary>A hint for Whisper, kept well inside its limit.</summary>
    public string Prompt
    {
        get
        {
            var text = "";
            foreach (var t in Terms) { if (text.Length + t.Length > 500) break; text += (text.Length == 0 ? "" : ", ") + t; }
            return text.Length == 0 ? "" : text + ".";
        }
    }
    public string Correct(string text) => _rules.Aggregate(text, (s, r) => r.Heard.Replace(s, _ => r.Right));
}
