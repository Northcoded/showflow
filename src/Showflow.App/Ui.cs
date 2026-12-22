using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Showflow.App;

/// <summary>Small helpers for building the interface in code.</summary>
internal static class Ui
{
    private static IBrush B(string c) => new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.Parse(c));
    public static IBrush Ink => AppTheme.Text;
    public static IBrush Dim => AppTheme.Text2;
    public static IBrush Faint => AppTheme.Text3;
    public static IBrush Stage => AppTheme.Sunken;
    public static IBrush Raised => AppTheme.Surface3;
    public static IBrush Accent => AppTheme.Selection;
    public static IBrush OnAccent => AppTheme.OnPrimary;
    public static IBrush Red => AppTheme.Record;

    /// <summary>Digits of equal width, so that a running clock does not wobble.</summary>
    public static FontFeatureCollection Digits => [FontFeature.Parse("tnum")];

    /// <summary>A line icon that takes the colour of the text around it.</summary>
    public static Control Icon(string path, double size = 18, IBrush? color = null, bool solid = false)
    {
        var p = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(path), StrokeThickness = 1.9, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round, Width = 24, Height = 24 };
        if (color is not null) { p.Stroke = color; if (solid) p.Fill = color; }
        else
        {
            p[!Avalonia.Controls.Shapes.Shape.StrokeProperty] = p[!TextBlock.ForegroundProperty];
            if (solid) p[!Avalonia.Controls.Shapes.Shape.FillProperty] = p[!TextBlock.ForegroundProperty];
        }
        return new Viewbox { Width = size, Height = size, Child = p, VerticalAlignment = VerticalAlignment.Center };
    }
    public static Control IconText(string icon, string text, bool down = false)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { Icon(icon, 17), new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center } } };
        if (down) row.Children.Add(Icon(Icons.Down, 13));
        return row;
    }
    public static Button IconButton(string icon, string tip, Action click, double size = 18) => IconButton(icon, tip, () => { click(); return Task.CompletedTask; }, size);
    public static Button IconButton(string icon, string tip, Func<Task> click, double size = 18)
    {
        var b = Button("", click, tip); b.Content = Icon(icon, size); b.Classes.Add("ghost"); b.Classes.Add("icon");
        Avalonia.Automation.AutomationProperties.SetName(b, tip);
        return b;
    }
    public static Button With(this Button b, string icon) { b.Content = IconText(icon, (string)b.Content!); return b; }
    public static T Quiet<T>(this T b) where T : Control { b.Classes.Add("ghost"); return b; }

    public static MenuItem Item(string icon, string text, Func<Task> click, string? keys = null)
    {
        var m = new MenuItem { Header = text, Icon = Icon(icon, 17) };
        if (keys is not null) m.InputGesture = Avalonia.Input.KeyGesture.Parse(keys);
        m.Click += async (_, _) => await Guard(m, click);
        return m;
    }
    public static MenuItem Item(string icon, string text, Action click, string? keys = null) => Item(icon, text, () => { click(); return Task.CompletedTask; }, keys);
    public static Button Menu(Button b, params Control[] items)
    {
        var f = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        foreach (var i in items) f.Items.Add(i);
        b.Flyout = f;
        return b;
    }

    public static Button Button(string text, Action click, string? tip = null) => Button(text, () => { click(); return Task.CompletedTask; }, tip);
    public static Button Button(string text, Func<Task> click, string? tip = null)
    {
        var b = new Button { Content = text };
        if (tip is not null) ToolTip.SetTip(b, tip);
        b.Click += async (_, _) => await Guard(b, click);
        return b;
    }
    /// <summary>Runs an action once at a time and shows any error instead of crashing.</summary>
    public static async Task Guard(Control at, Func<Task> action)
    {
        at.IsEnabled = false;
        try { await action(); }
        catch (OperationCanceledException) { }
        catch (Exception e) { await Dialogs.Message(at, "That didn’t work", e.Message); }
        finally { at.IsEnabled = true; }
    }
    public static T Primary<T>(this T b) where T : Control { b.Classes.Add("primary"); return b; }
    public static StackPanel Row(params Control[] items) => Fill(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 }, items);
    public static StackPanel Column(params Control[] items) => Fill(new StackPanel { Spacing = 8 }, items);
    private static StackPanel Fill(StackPanel p, Control[] items) { p.Children.AddRange(items); return p; }
    public static TextBlock Text(string s, double size = 14, bool bold = false, IBrush? color = null) => new()
    {
        Text = s, FontSize = size, FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal, TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center, Foreground = color ?? Ink
    };
    public static Control Labeled(string label, Control c) { c.HorizontalAlignment = HorizontalAlignment.Stretch; return new StackPanel { Spacing = 3, Children = { Text(label, 12, color: Dim), c } }; }
    public static ComboBox Choice<T>(IEnumerable<T> items, T selected, Action<T>? changed = null)
    {
        var c = new ComboBox { ItemsSource = items.ToList(), SelectedItem = selected };
        if (changed is not null) c.SelectionChanged += (_, _) => { if (c.SelectedItem is T v) changed(v); };
        return c;
    }
    public static CheckBox Check(string text, bool value, Action<bool>? changed = null)
    {
        var c = new CheckBox { Content = text, IsChecked = value };
        c.IsCheckedChanged += (_, _) => changed?.Invoke(c.IsChecked == true);
        return c;
    }
    public static Control Slider(string label, double value, double min, double max, Func<double, string> show, Action<double> changed)
    {
        var text = Text($"{label}: {show(value)}", 12, color: Dim);
        var s = new Slider { Minimum = min, Maximum = max, Value = value };
        s.PropertyChanged += (_, e) => { if (e.Property == Avalonia.Controls.Primitives.RangeBase.ValueProperty) { text.Text = $"{label}: {show(s.Value)}"; changed(s.Value); } };
        return new StackPanel { Children = { text, s } };
    }
    /// <summary>A field that applies on Enter or when the user leaves it, and goes back to the old value if it isn't valid.</summary>
    public static TextBox Field(string value, Func<string, bool> commit)
    {
        var box = new TextBox { Text = value };
        var last = value;
        void Apply() { if (box.Text == last) return; if (commit(box.Text ?? "")) last = box.Text ?? ""; else box.Text = last; }
        box.LostFocus += (_, _) => Apply();
        box.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Enter && !box.AcceptsReturn) { Apply(); e.Handled = true; } };
        return box;
    }
}

internal static class Dialogs
{
    private static Window Make(string title, Control content) => new()
    {
        Title = title, SizeToContent = SizeToContent.WidthAndHeight, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
        Content = new Border { Padding = new Thickness(24), MaxWidth = 520, MinWidth = 340, Child = content }
    };
    public static StackPanel Spaced(params Control[] items) { var c = Ui.Column(items); c.Spacing = 14; return c; }
    public static Control Right(params Control[] buttons) { var r = Ui.Row(buttons); r.Spacing = 8; r.HorizontalAlignment = HorizontalAlignment.Right; return r; }
    private static Window? Owner(Visual at) => TopLevel.GetTopLevel(at) as Window ?? MainWindow.Instance;

    public static async Task Message(Visual at, string title, string text)
    {
        if (Owner(at) is not { IsVisible: true } owner) return;
        var w = Make(title, Ui.Text(""));
        var ok = new Button { Content = "OK", IsDefault = true, IsCancel = true };
        ok.Click += (_, _) => w.Close();
        ok.Primary();
        ((Border)w.Content!).Child = Spaced(Ui.Text(title, 18, true), Ui.Text(text, color: Ui.Dim), Right(ok));
        await w.ShowDialog(owner);
    }
    /// <summary>Asks before something happens. <paramref name="forGood"/> marks what can't be undone, with the red button.</summary>
    public static async Task<bool> Confirm(Visual at, string title, string text, string action, bool forGood = false)
    {
        if (Owner(at) is not { } owner) return false;
        var w = Make(title, Ui.Text(""));
        var yes = new Button { Content = action }; var no = new Button { Content = "Cancel", IsDefault = true, IsCancel = true };
        yes.Click += (_, _) => w.Close(true); no.Click += (_, _) => w.Close(false);
        if (forGood) yes.Classes.Add("destructive"); else yes.Primary();
        ((Border)w.Content!).Child = Spaced(Ui.Text(title, 18, true), Ui.Text(text, color: Ui.Dim), Right(no, yes));
        return await w.ShowDialog<bool>(owner);
    }
    public enum Recovered { Later, Open, Trash }

    /// <summary>
    /// After a crash, as designed: what was saved of a recording that didn't finish, with a picture from it, and
    /// Move to Trash, Decide later or Open in editor.
    /// </summary>
    public static async Task<Recovered> Recovery(Visual at, Showflow.Core.RecordingProject p, Avalonia.Media.Imaging.Bitmap? picture)
    {
        if (Owner(at) is not { IsVisible: true } owner) return Recovered.Later;
        var w = Make("Recover a recording", Ui.Text(""));
        var trash = new Button { Content = "Move to Trash" }; var later = new Button { Content = "Decide later", IsCancel = true }; var open = new Button { Content = "Open in editor", IsDefault = true }.Primary();
        trash.Click += (_, _) => w.Close(Recovered.Trash); later.Click += (_, _) => w.Close(Recovered.Later); open.Click += (_, _) => w.Close(Recovered.Open);
        var length = p.Duration.TotalHours >= 1 ? p.Duration.ToString(@"h\:mm\:ss") : p.Duration.ToString(@"m\:ss");
        var thumb = new Border
        {
            Width = 160, Height = 90, CornerRadius = new CornerRadius(8), ClipToBounds = true, Background = Ui.Raised,
            Child = new Panel
            {
                Children =
                {
                    picture is null ? new Panel() : new Image { Source = picture, Stretch = Avalonia.Media.Stretch.UniformToFill },
                    new Border { Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromArgb(190, 0, 0, 0)), CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 2),
                        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(6),
                        Child = new TextBlock { Text = length, FontSize = 12, FontWeight = Avalonia.Media.FontWeight.SemiBold, Foreground = Avalonia.Media.Brushes.White, FontFeatures = Ui.Digits } },
                },
            },
        };
        var when = p.CreatedAt.ToLocalTime().DateTime;
        var day = when.Date == DateTime.Today ? "today" : when.Date == DateTime.Today.AddDays(-1) ? "yesterday" : when.ToString("d MMM");
        var tracks = p.AudioTracks.Count == 0 ? "video" : "video and " + string.Join(" and ", p.AudioTracks.Select(a => a.Kind switch { Showflow.Core.AudioKind.Microphone => "microphone", Showflow.Core.AudioKind.System => "computer sound", _ => "sound" }).Distinct());
        var minutes = p.Duration.TotalMinutes >= 1 ? $"{(int)p.Duration.TotalMinutes} min {p.Duration.Seconds} s" : $"{p.Duration.Seconds} s";
        var info = new StackPanel
        {
            Spacing = 3, VerticalAlignment = VerticalAlignment.Center,
            Children = { Ui.Text($"Recording from {day}, {when:h:mm tt}", 15, true), Ui.Text($"{minutes} of {tracks}", 13, color: Ui.Dim), Ui.Text("The last few seconds may be missing", 13, color: Ui.Dim) },
        };
        var card = new Border { Padding = new Thickness(12), CornerRadius = new CornerRadius(10), Background = Ui.Stage, BorderBrush = Ui.Raised, BorderThickness = new Thickness(1),
            Child = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 14, Children = { thumb, info } } };
        ((Border)w.Content!).Child = Spaced(Ui.Text("We saved a recording that didn’t finish", 18, true), Ui.Text("Showflow closed while you were recording. Here’s what we could keep.", color: Ui.Dim), card,
            new DockPanel { Children = { trash, Right(later, open) } });
        DockPanel.SetDock(trash, Dock.Left);
        return await w.ShowDialog<Recovered>(owner);
    }

    /// <summary>Asks for one line of text. Null when cancelled or left empty.</summary>
    public static async Task<string?> Ask(Visual at, string title, string label, string value, string action)
    {
        if (Owner(at) is not { } owner) return null;
        var w = Make(title, Ui.Text(""));
        var box = new TextBox { Text = value, MinWidth = 340 };
        var yes = new Button { Content = action, IsDefault = true }.Primary(); var no = new Button { Content = "Cancel", IsCancel = true };
        yes.Click += (_, _) => w.Close(box.Text); no.Click += (_, _) => w.Close(null);
        ((Border)w.Content!).Child = Spaced(Ui.Text(title, 18, true), Ui.Labeled(label, box), Right(no, yes));
        w.Opened += (_, _) => { box.Focus(); box.SelectAll(); };
        var answer = await w.ShowDialog<string?>(owner);
        return string.IsNullOrWhiteSpace(answer) ? null : answer.Trim();
    }
    /// <summary>Shows progress with a Cancel button while work runs.</summary>
    /// <summary>
    /// The progress window, shared by Find, Polish, transcripts and exports (designed): steps already done with a tick,
    /// what it's doing ("Reading 2:10 of 7:48" when <paramref name="length"/> is given), a bar, the time left, and
    /// <paramref name="note"/> (such as "nothing is uploaded").
    /// </summary>
    public static async Task Progress(Visual at, string title, Func<IProgress<double>, CancellationToken, Task> work, string[]? done = null, TimeSpan? length = null, string? doing = null, string? note = null)
    {
        var owner = Owner(at)!;
        using var stop = new CancellationTokenSource();
        var bar = new ProgressBar { Minimum = 0, Maximum = 1, Width = 360 };
        var label = Ui.Text("Starting…", 12, color: Ui.Dim);
        var step = Ui.Text(doing ?? "", 14, true); step.IsVisible = doing is not null || length is not null;
        var cancel = new Button { Content = "Cancel" };
        var ticks = new StackPanel { Spacing = 4 };
        foreach (var d in done ?? []) ticks.Children.Add(new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8, Children = { Ui.Icon(Icons.Check, 15, Ui.Accent), Ui.Text(d, 13, color: Ui.Dim) } });
        var w = Make(title, Spaced(Ui.Text(title, 18, true), ticks, step, bar, label, Right(cancel)));
        string Clock(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
        var finished = false;
        cancel.Click += (_, _) => { label.Text = "Cancelling…"; stop.Cancel(); };
        w.Closing += (_, e) => { if (!finished) { e.Cancel = true; stop.Cancel(); } };
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var progress = new Progress<double>(v =>
        {
            bar.Value = v;
            var left = v > 0.03 ? TimeSpan.FromSeconds(clock.Elapsed.TotalSeconds * (1 - v) / v) : (TimeSpan?)null;
            if (length is { } all) step.Text = $"{doing ?? "Reading"} {Clock(all * Math.Clamp(v, 0, 1))} of {Clock(all)}";
            if (!stop.IsCancellationRequested) label.Text = (left is { } l ? $"About {(l.TotalSeconds < 60 ? $"{Math.Ceiling(l.TotalSeconds)} s" : $"{Math.Ceiling(l.TotalMinutes)} min")} left" : $"{v:P0}") + (note is null ? "" : " · " + note);
        });
        var shown = w.ShowDialog(owner);
        try { await Task.Run(() => work(progress, stop.Token)); }
        finally { finished = true; w.Close(); await shown; }
    }
}
