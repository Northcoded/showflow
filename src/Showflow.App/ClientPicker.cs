using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Showflow.Storage;

namespace Showflow.App;

/// <summary>
/// Picks a recording's client: search or type a new name, recent clients from your other recordings, or none.
/// Used in the editor's top bar and in its Details panel.
/// </summary>
internal sealed class ClientPicker : UserControl
{
    private readonly LocalProjectStore _store;
    private readonly Func<string?> _current;
    private readonly Action<string?> _choose;
    private readonly TextBox _search = new() { Watermark = "Search or add a client" };
    private readonly StackPanel _list = new() { Spacing = 1 };
    private List<string> _clients = [];

    public ClientPicker(LocalProjectStore store, Func<string?> current, Action<string?> choose)
    {
        _store = store; _current = current; _choose = choose;
        Width = 280;
        _search.TextChanged += (_, _) => Show();
        _search.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            var typed = (_search.Text ?? "").Trim();
            if (typed.Length > 0) _choose(_clients.FirstOrDefault(c => c.Equals(typed, StringComparison.OrdinalIgnoreCase)) ?? typed);
        };
        Content = new StackPanel { Spacing = 8, Children = { _search, _list } };
        AttachedToVisualTree += async (_, _) =>
        {
            _search.Text = "";
            _clients = (await _store.ListAsync()).Select(p => p.Client?.Trim()).OfType<string>().Where(c => c.Length > 0)
                .GroupBy(c => c, StringComparer.OrdinalIgnoreCase).Select(g => g.Key).ToList(); // newest recordings first, so recent clients lead
            Show();
            _search.Focus();
        };
    }

    private void Show()
    {
        var typed = (_search.Text ?? "").Trim();
        var current = _current();
        _list.Children.Clear();
        var matches = _clients.Where(c => typed.Length == 0 || c.Contains(typed, StringComparison.OrdinalIgnoreCase)).Take(8).ToList();
        if (typed.Length == 0 && matches.Count > 0) _list.Children.Add(new TextBlock { Text = "RECENT", Classes = { "section" }, Margin = new Thickness(8, 2, 0, 4) });
        foreach (var c in matches) _list.Children.Add(Row(c, null, string.Equals(c, current, StringComparison.OrdinalIgnoreCase), () => _choose(c)));
        if (typed.Length > 0 && !_clients.Any(c => c.Equals(typed, StringComparison.OrdinalIgnoreCase)))
            _list.Children.Add(Row($"Add “{typed}”", Icons.Plus, false, () => _choose(typed)));
        _list.Children.Add(new Border { Height = 1, Background = AppTheme.Border, Margin = new Thickness(0, 4) });
        _list.Children.Add(Row("No client", Icons.Close, string.IsNullOrWhiteSpace(current), () => _choose(null)));
    }

    private static Button Row(string text, string? icon, bool chosen, Action pick)
    {
        var inside = new DockPanel();
        if (chosen) { var tick = Ui.Icon(Icons.Check, 15); DockPanel.SetDock(tick, Dock.Right); inside.Children.Add(tick); }
        if (icon is not null) { var i = Ui.Icon(icon, 15, AppTheme.Text3); i.Margin = new Thickness(0, 0, 8, 0); DockPanel.SetDock(i, Dock.Left); inside.Children.Add(i); }
        inside.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        var b = new Button { Classes = { "row" }, Height = 36, Content = inside };
        b.Classes.Set("on", chosen);
        b.Click += (_, _) => pick();
        return b;
    }
}
