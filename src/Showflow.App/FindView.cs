using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Showflow.Core;
using Showflow.Media;

namespace Showflow.App;

/// <summary>
/// Searches a recording for words: what was said (the transcript) and what was on screen (read on this computer once,
/// then kept beside the recording). A result jumps there; something found on screen can be covered in one click.
/// </summary>
internal sealed class FindView : UserControl
{
    private readonly EditHistory _edit;
    private readonly string _file;
    private readonly TextBox _query = new() { Watermark = "Find words said or shown…" };
    private readonly StackPanel _results = new() { Spacing = 2 };
    private readonly StackPanel _offer;
    private List<ScreenLine>? _screen;
    public event Action<TimeSpan>? Go;
    public event Func<Task>? ReadScreenRequested;

    public FindView(EditHistory edit, string file)
    {
        (_edit, _file) = (edit, file);
        _screen = ScreenIndex.Load(file);
        var read = Ui.Button("Read the screen…", () => ReadScreenRequested?.Invoke() ?? Task.CompletedTask).With(Icons.Search);
        _offer = Ui.Column(Ui.Text(TextFinder.IsReady ? "To search what was on screen too, Showflow reads it once on this computer. It takes a little while; nothing is uploaded."
            : $"To search what was on screen too, Showflow reads it once on this computer. It downloads a {TextFinder.Megabytes} MB text model first; nothing is uploaded.", 13, color: Ui.Dim), read);
        _offer.Margin = new Thickness(0, 4, 0, 10);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        timer.Tick += (_, _) => { timer.Stop(); Refresh(); };
        _query.TextChanged += (_, _) => { timer.Stop(); timer.Start(); };
        var top = Ui.Column(_query, _offer);
        top.Margin = new Thickness(0, 0, 0, 8);
        var dock = new DockPanel(); DockPanel.SetDock(top, Dock.Top);
        dock.Children.Add(top); dock.Children.Add(new ScrollViewer { Content = _results });
        Content = dock;
        Refresh();
    }

    public void FocusSearch() { _query.Focus(); _query.SelectAll(); }

    public void ScreenRead(List<ScreenLine> lines) { _screen = lines; Refresh(); }

    public void Refresh()
    {
        _offer.IsVisible = _screen is null;
        _results.Children.Clear();
        var words = _query.Text?.Trim() ?? "";
        if (words.Length == 0)
        {
            _results.Children.Add(Ui.Text(_screen is null ? "Type to search the transcript." : $"Type to search the transcript and {_screen.Count} lines read on screen.", 13, color: Ui.Faint));
            return;
        }
        var p = _edit.Current;
        var said = Captions.Of(p).Where(c => c.Text.Contains(words, StringComparison.CurrentCultureIgnoreCase)).Take(100).ToList();
        var shown = _screen is null ? [] : ScreenIndex.Search(_screen, words).Take(100).ToList();
        if (said.Count == 0 && shown.Count == 0) { _results.Children.Add(Ui.Text($"Nothing found for “{words}”.", 13, color: Ui.Dim)); return; }
        if (said.Count > 0)
        {
            _results.Children.Add(Heading($"Said · {said.Count}"));
            foreach (var c in said) _results.Children.Add(Result(c.Start, c.Text, Timeline.IsRemoved(p, c.Start), null));
        }
        if (shown.Count > 0)
        {
            _results.Children.Add(Heading($"On screen · {shown.Count}"));
            foreach (var l in shown) _results.Children.Add(Result(l.Start, l.Text, Timeline.IsRemoved(p, l.Start), l));
        }
    }

    private static Control Heading(string text) => new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = Ui.Faint, Margin = new Thickness(4, 10, 0, 2) };

    private Control Result(TimeSpan at, string text, bool cut, ScreenLine? line)
    {
        var time = new TextBlock { Text = TimeText.Format(at), FontSize = 13, FontFeatures = Ui.Digits, Foreground = Ui.Dim, Width = 48, VerticalAlignment = VerticalAlignment.Center };
        var words = new TextBlock { Text = text, FontSize = 14, TextWrapping = TextWrapping.Wrap, Foreground = Ui.Ink, Opacity = cut ? 0.45 : 1, VerticalAlignment = VerticalAlignment.Center };
        var row = new DockPanel();
        DockPanel.SetDock(time, Dock.Left); row.Children.Add(time);
        if (line is not null)
        {
            var covered = _edit.Current.Events.OfType<AnnotationEvent>().Any(a => a.IsRedaction && a.Start <= line.Start && a.End >= line.End && a.X <= line.X && a.Y <= line.Y && a.X + a.Width >= line.X + line.Width && a.Y + a.Height >= line.Y + line.Height);
            var cover = new Button { Content = covered ? "Covered" : "Cover", IsEnabled = !covered, Classes = { "small" }, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
            ToolTip.SetTip(cover, "Hide this line for as long as it’s on screen");
            cover.Click += (_, _) => { Cover(line); Refresh(); };
            DockPanel.SetDock(cover, Dock.Right); row.Children.Add(cover);
        }
        row.Children.Add(words);
        var button = new Button { Content = row, Classes = { "row" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        ToolTip.SetTip(button, cut ? "Go to this moment (it’s cut out of the video)" : "Go to this moment");
        button.Click += (_, _) => Go?.Invoke(at);
        return button;
    }

    private void Cover(ScreenLine l)
    {
        var p = _edit.Current;
        var spare = l.Height * 0.3;
        var mask = new AnnotationEvent
        {
            Shape = AnnotationShape.Mask, Color = "#1F2937", Animate = false, Text = "Text on screen",
            X = Math.Max(0, l.X - spare * p.Height / Math.Max(1, p.Width)), Y = Math.Max(0, l.Y - spare), Width = Math.Min(1, l.Width + 2 * spare * p.Height / Math.Max(1, p.Width)), Height = Math.Min(1, l.Height + 2 * spare),
            // From the look before to the look after, as the private-details check does.
            Start = l.Start - TimeSpan.FromSeconds(1) < TimeSpan.Zero ? TimeSpan.Zero : l.Start - TimeSpan.FromSeconds(1),
        };
        var end = l.End > p.Duration ? p.Duration : l.End;
        _edit.Apply(p with { Events = [.. p.Events, mask with { Duration = end - mask.Start }] });
    }
}
