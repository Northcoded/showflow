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
        _offer = Ui.Column(Ui.Text("Search text on screen too", 14, true),
            Ui.Text("Showflow reads the screen once, on this computer. It takes about a minute and is saved with the recording." +
                (TextFinder.IsReady ? "" : $" The first time it downloads the screen reader ({TextFinder.Megabytes} MB)."), 13, color: Ui.Dim), read);
        _offer.Spacing = 6;
        _offer.Margin = new Thickness(0, 4, 0, 10);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        timer.Tick += (_, _) => { timer.Stop(); Refresh(); };
        _query.TextChanged += (_, _) => { timer.Stop(); timer.Start(); };
        var top = Ui.Column(Ui.Text("Find in this recording", 13, true, Ui.Dim), _query, _offer);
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
            _results.Children.Add(Ui.Text(_screen is null ? "Type to search what was said." : "Type to search…", 14, _screen is not null, _screen is null ? Ui.Faint : Ui.Ink));
            if (_screen is not null)
                _results.Children.Add(Ui.Text("Searches what was said and text on screen." + (ScreenIndex.ReadOn(_file) is { } on ? $" Screen read {on:MMM d}." : ""), 13, color: Ui.Dim));
            _results.Children.Add(Ui.Text("Ctrl+F from anywhere in the editor", 12, color: Ui.Faint));
            return;
        }
        var p = _edit.Current;
        var said = Captions.Of(p).Where(c => c.Text.Contains(words, StringComparison.CurrentCultureIgnoreCase)).Take(100).ToList();
        var shown = _screen is null ? [] : ScreenIndex.Search(_screen, words).Take(100).ToList();
        if (said.Count == 0 && shown.Count == 0)
        {
            _results.Children.Add(Ui.Text($"Nothing found for “{words}”", 14, true));
            _results.Children.Add(Ui.Text(_screen is null ? "Try fewer letters." : "Try fewer letters. Text on screen is read by machine, so spelling can be a little off.", 13, color: Ui.Dim));
            return;
        }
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
        var notes = new List<string>();
        if (said.Concat<object>(shown).Any() && (said.Any(c => Timeline.IsRemoved(p, c.Start)) || shown.Any(l => Timeline.IsRemoved(p, l.Start)))) notes.Add("Faded rows were cut from the video");
        notes.Add("Ignores capitals and spaces");
        _results.Children.Add(new TextBlock { Text = string.Join(" · ", notes), FontSize = 12, Foreground = Ui.Faint, Margin = new Thickness(4, 12, 0, 0), TextWrapping = TextWrapping.Wrap });
    }

    private static Control Heading(string text) => new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = Ui.Faint, Margin = new Thickness(4, 10, 0, 2) };

    private Control Result(TimeSpan at, string text, bool cut, ScreenLine? line)
    {
        var time = new TextBlock { Text = TimeText.Format(at), FontSize = 13, FontFeatures = Ui.Digits, Foreground = Ui.Dim, Width = 48, VerticalAlignment = VerticalAlignment.Center };
        // The matched words lit, as designed; rows cut from the video faded (still readable) with a "Cut" tag.
        var words = new TextBlock { FontSize = 14, TextWrapping = TextWrapping.Wrap, Foreground = cut ? new SolidColorBrush(Color.Parse("#8A8A93")) : Ui.Ink, VerticalAlignment = VerticalAlignment.Center };
        var (from, length) = ScreenIndex.Locate(text, _query.Text?.Trim() ?? "");
        if (length > 0)
        {
            words.Inlines = new Avalonia.Controls.Documents.InlineCollection
            {
                new Avalonia.Controls.Documents.Run(text[..from]),
                new Avalonia.Controls.Documents.Run(text.Substring(from, length)) { Background = new SolidColorBrush(Color.FromArgb(cut ? (byte)31 : (byte)71, 255, 197, 107)) },
                new Avalonia.Controls.Documents.Run(text[(from + length)..]),
            };
        }
        else words.Text = text;
        var row = new DockPanel();
        DockPanel.SetDock(time, Dock.Left); row.Children.Add(time);
        if (line is not null)
        {
            var mid = line.Start + (line.End - line.Start) / 2; // a cover that follows the text is wherever its path has it then
            var covered = _edit.Current.Events.OfType<AnnotationEvent>().Where(a => a.IsRedaction && a.Start <= line.Start && a.End >= line.End).Select(a => a.At(mid))
                .Any(a => a.X <= line.X + 0.002 && a.Y <= line.Y + 0.002 && a.X + a.Width >= line.X + line.Width - 0.002 && a.Y + a.Height >= line.Y + line.Height - 0.002);
            var cover = new Button { Content = covered ? "Covered" : "Cover", IsEnabled = !covered, Classes = { "small" }, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
            ToolTip.SetTip(cover, "Hide this line for as long as it’s on screen");
            cover.Click += async (_, _) =>
            {
                cover.IsEnabled = false; cover.Content = "Covering…";
                try { await CoverAsync(line); }
                catch (Exception e) when (e is not OperationCanceledException) { await Dialogs.Message(this, "Couldn’t cover that line", e.Message); }
                Refresh();
            };
            DockPanel.SetDock(cover, Dock.Right); row.Children.Add(cover);
        }
        if (cut)
        {
            var tag = new Border { CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 1), Margin = new Thickness(6, 0, 0, 0), Background = AppTheme.Border, VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = "Cut", FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = Ui.Dim } };
            DockPanel.SetDock(tag, Dock.Right); row.Children.Add(tag);
        }
        row.Children.Add(words);
        var button = new Button { Content = row, Classes = { "row" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var key = (at, text);
        if (_chosen == key) button.Background = new SolidColorBrush(Color.Parse("#23232A"));
        ToolTip.SetTip(button, cut ? "Go to this moment (it’s cut out of the video)" : "Go to this moment");
        button.Click += (_, _) => { _chosen = key; Go?.Invoke(at); Refresh(); };
        return button;
    }

    private (TimeSpan, string)? _chosen;

    /// <summary>Covers a line for as long as it's on screen, following it when the page scrolls.</summary>
    private async Task CoverAsync(ScreenLine l)
    {
        var p = _edit.Current;
        var mask = await PrivateText.CoverLineAsync(_file, p, _screen ?? [l], l);
        _edit.Apply(_edit.Current with { Events = [.. _edit.Current.Events, mask] });
    }
}
