namespace Showflow.Core;

public sealed class EditHistory(RecordingProject project)
{
    private readonly Stack<RecordingProject> _undo = new(), _redo = new();
    private string? _mergeKey;
    public RecordingProject Current { get; private set; } = project;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public event Action? Changed;

    /// <param name="mergeKey">Consecutive edits with the same key (one drag, one slider) undo as a single step.</param>
    public void Apply(RecordingProject next, string? mergeKey = null)
    {
        if (ReferenceEquals(next, Current)) return;
        if (mergeKey is null || mergeKey != _mergeKey) _undo.Push(Current);
        _mergeKey = mergeKey;
        _redo.Clear();
        Set(next);
    }
    public void EndMerge() => _mergeKey = null;
    public void Undo() { if (CanUndo) { _redo.Push(Current); _mergeKey = null; Set(_undo.Pop()); } }
    public void Redo() { if (CanRedo) { _undo.Push(Current); _mergeKey = null; Set(_redo.Pop()); } }
    private void Set(RecordingProject p) { Current = p with { ModifiedAt = DateTimeOffset.UtcNow }; Changed?.Invoke(); }

    public void AddEvent(EditorEvent e) => Apply(Current with { Events = [.. Current.Events, e] });
    public void RemoveEvent(Guid id) => Apply(Current with { Events = Current.Events.Where(e => e.Id != id).ToList() });
    public void ReplaceEvent(EditorEvent e, string? mergeKey = null) =>
        Apply(Current with { Events = Current.Events.Select(x => x.Id == e.Id ? e : x).ToList() }, mergeKey);
}

public static class TimeText
{
    /// <summary>Reads "75", "1:15", "1:15.5" or "0:01:15". TimeSpan.Parse would read "5:30" as five and a half hours.</summary>
    public static bool TryParse(string? text, out TimeSpan time)
    {
        time = default;
        var parts = (text ?? "").Trim().Split(':');
        if (parts.Length is 0 or > 3) return false;
        double total = 0;
        for (var i = 0; i < parts.Length; i++)
        {
            if (!double.TryParse(parts[i], System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var v)) return false;
            if (i > 0 && v >= 60) return false;
            total = total * 60 + v;
        }
        if (total > 360000) return false;
        time = TimeSpan.FromSeconds(total);
        return true;
    }
    public static string Format(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss\.f") : t.ToString(@"m\:ss\.f");
}
