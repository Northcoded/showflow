using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Showflow.App;

/// <summary>Small helpers for building the interface in code.</summary>
internal static class Ui
{
    public static readonly IBrush Dim = new SolidColorBrush(Color.Parse("#A4A7B5"));
    public static readonly IBrush Panel = new SolidColorBrush(Color.Parse("#22242B"));
    public static readonly IBrush Accent = new SolidColorBrush(Color.Parse("#7865EE"));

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
        VerticalAlignment = VerticalAlignment.Center, Foreground = color ?? Brushes.White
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
    private static Window? Owner(Visual at) => TopLevel.GetTopLevel(at) as Window ?? MainWindow.Instance;

    public static async Task Message(Visual at, string title, string text)
    {
        if (Owner(at) is not { IsVisible: true } owner) return;
        var w = Make(title, Ui.Text(""));
        var ok = new Button { Content = "OK", IsDefault = true, IsCancel = true };
        ok.Click += (_, _) => w.Close();
        ((Border)w.Content!).Child = Ui.Column(Ui.Text(title, 18, true), Ui.Text(text), ok);
        await w.ShowDialog(owner);
    }
    public static async Task<bool> Confirm(Visual at, string title, string text, string action)
    {
        if (Owner(at) is not { } owner) return false;
        var w = Make(title, Ui.Text(""));
        var yes = new Button { Content = action }; var no = new Button { Content = "Cancel", IsDefault = true, IsCancel = true };
        yes.Click += (_, _) => w.Close(true); no.Click += (_, _) => w.Close(false);
        ((Border)w.Content!).Child = Ui.Column(Ui.Text(title, 18, true), Ui.Text(text), Ui.Row(yes, no));
        return await w.ShowDialog<bool>(owner);
    }
    /// <summary>Shows progress with a Cancel button while work runs.</summary>
    public static async Task Progress(Visual at, string title, Func<IProgress<double>, CancellationToken, Task> work)
    {
        var owner = Owner(at)!;
        using var stop = new CancellationTokenSource();
        var bar = new ProgressBar { Minimum = 0, Maximum = 1, Width = 360 };
        var label = Ui.Text("Starting…", 12, color: Ui.Dim);
        var cancel = new Button { Content = "Cancel" };
        var w = Make(title, Ui.Column(Ui.Text(title, 18, true), bar, label, cancel));
        var finished = false;
        cancel.Click += (_, _) => { label.Text = "Cancelling…"; stop.Cancel(); };
        w.Closing += (_, e) => { if (!finished) { e.Cancel = true; stop.Cancel(); } };
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var progress = new Progress<double>(v =>
        {
            bar.Value = v;
            var left = v > 0.03 ? TimeSpan.FromSeconds(clock.Elapsed.TotalSeconds * (1 - v) / v) : (TimeSpan?)null;
            if (!stop.IsCancellationRequested) label.Text = $"{v:P0}" + (left is { } l ? $" · about {(l.TotalSeconds < 60 ? $"{Math.Ceiling(l.TotalSeconds)} s" : $"{Math.Ceiling(l.TotalMinutes)} min")} left" : "");
        });
        var shown = w.ShowDialog(owner);
        try { await Task.Run(() => work(progress, stop.Token)); }
        finally { finished = true; w.Close(); await shown; }
    }
}
