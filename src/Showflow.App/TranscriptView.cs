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
    public event Action? AssistRequested;
    private readonly Button _assist;
    public event Action<Guid>? RetakeRequested;

    public TranscriptView(EditHistory edit)
    {
        _edit = edit;
        // As designed: what it does, where it happens, and which model and language it will use.
        var model = SpeechPanel.Preferred();
        var language = System.Globalization.CultureInfo.GetCultureInfo(Showflow.Storage.AppSettings.Current.Language is { Length: > 0 } l && l != "auto" ? l : "en").EnglishName;
        var minutes = model.Name switch { "Tiny" or "Base" => "under a minute", "Small" => "about 1 min", _ => "a few minutes" };
        _empty = Ui.Column(Ui.Text("No transcript yet", 17, true),
            Ui.Text("Showflow can write one on this computer. Nothing is uploaded. Then you can edit the video by editing the text.", 13, color: Ui.Dim),
            Ui.Button("Write transcript", () => TranscribeRequested?.Invoke()).With(Icons.Speech).Primary(),
            Ui.Text($"Uses {model.Name} · {language} · {minutes}{(model.IsHere ? "" : $" · downloads {model.Megabytes} MB first")}", 12, color: Ui.Faint));
        _list.ItemTemplate = new FuncDataTemplate<Row>((r, _) => r is null ? new Panel() : Build(r));
        _list.Styles.Add(new Avalonia.Styling.Style(x => Avalonia.Styling.Selectors.OfType<ListBoxItem>(x)) { Setters = { new Avalonia.Styling.Setter(PaddingProperty, new Thickness(4, 4)) } });
        _assist = new Button { Content = Ui.IconText(Icons.Bot, "Title, chapters and summary…"), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 6) }.Quiet();
        ToolTip.SetTip(_assist, "Your AI helper reads the transcript and suggests them");
        _assist.Click += (_, _) => AssistRequested?.Invoke();
        var top = new DockPanel(); DockPanel.SetDock(_assist, Dock.Top);
        top.Children.Add(_assist); top.Children.Add(new Panel { Children = { _list, _empty } });
        Content = top;
    }

    /// <summary>Rebuilds the list only when its lines changed, so that typing in one is never interrupted.</summary>
    public void Refresh()
    {
        var p = _edit.Current;
        var rows = Captions.Of(p).Select(c => new Row(c.Id, c.Start, c.End, Timeline.IsRemoved(p, c.Start + c.Duration / 2),
            p.Events.OfType<VoiceoverEvent>().Any(v => c.Start + c.Duration / 2 is var mid && v.IsActiveAt(mid)))).ToList();
        _empty.IsVisible = rows.Count == 0; _list.IsVisible = _assist.IsVisible = rows.Count > 0;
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
        var go = new Button { Content = new TextBlock { Text = r.Start.ToString(r.Start.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss"), FontSize = 13, FontFeatures = Ui.Digits }, Classes = { "ghost", "small" }, Foreground = Ui.Dim };
        ToolTip.SetTip(go, "Go to this moment");
        go.Click += (_, _) => Go?.Invoke(r.Start);
        var cut = Ui.IconButton(r.Removed ? Icons.Restore : Icons.Cut, r.Removed ? "Put this sentence back" : "Cut this sentence out of the video",
            () => _edit.Apply(r.Removed ? Timeline.RestoreRange(_edit.Current, r.Start, r.End) : Timeline.RemoveRange(_edit.Current, r.Start, r.End)), 16);
        cut.Classes.Add("small");
        var box = new TextBox { Text = text, TextWrapping = TextWrapping.Wrap, AcceptsReturn = false, Classes = { "plain" }, Padding = new Thickness(6, 4), Opacity = r.Removed ? 0.4 : 1 };
        box.TextChanged += (_, _) =>
        {
            if (_edit.Current.Events.FirstOrDefault(e => e.Id == r.Id) is CaptionEvent c && box.Text != c.Text) _edit.ReplaceEvent(c with { Text = box.Text ?? "" }, "caption" + c.Id);
        };
        var retake = Ui.IconButton(Icons.Mic, r.Retaken ? "Re-recorded. Press to say it again." : "Say this sentence again", () => RetakeRequested?.Invoke(r.Id), 16);
        retake.Classes.Add("small"); retake.IsEnabled = !r.Removed;
        if (r.Retaken) retake.Foreground = Ui.Accent;
        var top = new DockPanel(); DockPanel.SetDock(cut, Dock.Right); DockPanel.SetDock(retake, Dock.Right); top.Children.Add(cut); top.Children.Add(retake); top.Children.Add(go); go.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
        return new StackPanel { Spacing = 2, Children = { top, box } };
    }
}
