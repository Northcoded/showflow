using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using Showflow.Core;

namespace Showflow.App;

/// <summary>The spoken words as a list: click a time to go there, correct the text, or cut a sentence out of the video.</summary>
internal sealed class TranscriptView : UserControl
{
    private sealed record Row(Guid Id, TimeSpan Start, TimeSpan End, bool Removed, bool Retaken);
    private readonly EditHistory _edit;
    private readonly ListBox _list = new() { Background = Brushes.Transparent, Padding = new Thickness(0) };
    private readonly StackPanel _empty;
    private List<Row> _rows = [];
    private int _current = -1;
    public event Action<TimeSpan>? Go;
    public event Action? TranscribeRequested;
    public event Action<Guid>? RetakeRequested;

    public TranscriptView(EditHistory edit)
    {
        _edit = edit;
        _empty = Ui.Column(Ui.Text("No transcript yet", 17, true), Ui.Text("Turn what you said into text. You can then cut the video by its words, add captions and fill in guides.", 13, color: Ui.Dim),
            Ui.Button("Transcribe…", () => TranscribeRequested?.Invoke()).Primary());
        _list.ItemTemplate = new FuncDataTemplate<Row>((r, _) => r is null ? new Panel() : Build(r));
        _list.Styles.Add(new Avalonia.Styling.Style(x => Avalonia.Styling.Selectors.OfType<ListBoxItem>(x)) { Setters = { new Avalonia.Styling.Setter(PaddingProperty, new Thickness(4, 5)) } });
        Content = new Panel { Children = { _list, _empty } };
    }

    /// <summary>Rebuilds the list only when its lines changed, so that typing in one is never interrupted.</summary>
    public void Refresh()
    {
        var p = _edit.Current;
        var rows = Captions.Of(p).Select(c => new Row(c.Id, c.Start, c.End, Timeline.IsRemoved(p, c.Start + c.Duration / 2),
            p.Events.OfType<VoiceoverEvent>().Any(v => c.Start + c.Duration / 2 is var mid && v.IsActiveAt(mid)))).ToList();
        _empty.IsVisible = rows.Count == 0; _list.IsVisible = rows.Count > 0;
        if (rows.SequenceEqual(_rows)) return;
        _rows = rows; _list.ItemsSource = rows;
    }

    public void Follow(TimeSpan t, bool playing)
    {
        var i = _rows.FindIndex(r => t >= r.Start && t < r.End);
        if (i < 0 || i == _current) return;
        _current = i; _list.SelectedIndex = i;
        if (playing) _list.ScrollIntoView(i);
    }

    private Control Build(Row r)
    {
        var text = (_edit.Current.Events.FirstOrDefault(e => e.Id == r.Id) as CaptionEvent)?.Text ?? "";
        var go = new Button { Content = TimeText.Format(r.Start), FontSize = 11, Padding = new Thickness(6, 2) };
        go.Click += (_, _) => Go?.Invoke(r.Start);
        var cut = new Button { Content = r.Removed ? "Put back" : "Cut", FontSize = 11, Padding = new Thickness(6, 2) };
        ToolTip.SetTip(cut, r.Removed ? "Returns this sentence to the video" : "Removes this sentence from the video");
        cut.Click += (_, _) => _edit.Apply(r.Removed ? Timeline.RestoreRange(_edit.Current, r.Start, r.End) : Timeline.RemoveRange(_edit.Current, r.Start, r.End));
        var box = new TextBox { Text = text, TextWrapping = TextWrapping.Wrap, AcceptsReturn = false, FontSize = 13, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(2), Opacity = r.Removed ? 0.45 : 1 };
        box.TextChanged += (_, _) =>
        {
            if (_edit.Current.Events.FirstOrDefault(e => e.Id == r.Id) is CaptionEvent c && box.Text != c.Text) _edit.ReplaceEvent(c with { Text = box.Text ?? "" }, "caption" + c.Id);
        };
        var retake = new Button { Content = r.Retaken ? "Re-recorded" : "Re-record", FontSize = 11, Padding = new Thickness(6, 2), Margin = new Thickness(0, 0, 4, 0), IsEnabled = !r.Removed };
        ToolTip.SetTip(retake, "Say this sentence again; the new take replaces the original voice");
        retake.Click += (_, _) => RetakeRequested?.Invoke(r.Id);
        if (r.Retaken) retake.Classes.Add("primary");
        var top = new DockPanel(); DockPanel.SetDock(cut, Dock.Right); DockPanel.SetDock(retake, Dock.Right); top.Children.Add(cut); top.Children.Add(retake); top.Children.Add(go); go.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
        return new StackPanel { Spacing = 2, Children = { top, box } };
    }
}
