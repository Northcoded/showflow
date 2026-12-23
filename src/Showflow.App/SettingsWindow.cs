using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Showflow.Storage;

namespace Showflow.App;

/// <summary>
/// Settings from the design: a menu on the left, one page at a time on the right. Only things that work are
/// listed; the camera page arrives with the camera.
/// </summary>
internal sealed class SettingsWindow : Window
{
    private static SettingsWindow? _open;
    private readonly MainWindow _main;
    private readonly ContentControl _page = new() { Classes = { "page" } };
    private readonly StackPanel _menu = new() { Spacing = 2 };
    private readonly Dictionary<string, Func<Control>> _pages;

    public static void Open(MainWindow main, string page = "General")
    {
        if (_open is { } w) { w.Go(page); w.Activate(); return; }
        _open = new SettingsWindow(main);
        _open.Closed += (_, _) => _open = null;
        _open.Go(page);
        _open.Show(main);
    }

    private SettingsWindow(MainWindow main)
    {
        _main = main;
        Title = "Settings"; Width = 980; Height = 680; MinWidth = 760; MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        if (main.Classes.Contains("contrast")) Classes.Add("contrast");
        AppTheme.Glass(this, true);
        AppTheme.Changed += Repaint;
        Closed += (_, _) => AppTheme.Changed -= Repaint;
        _pages = new()
        {
            ["General"] = General, ["Recording"] = Recording, ["Shortcuts"] = Shortcuts, ["Speech"] = Speech, ["AI helper"] = Assistant,
            ["Accessibility"] = Accessibility, ["Trash"] = Trash, ["About"] = About,
        };
        foreach (var name in _pages.Keys)
        {
            var b = new Button { Classes = { "row" }, Content = name, Tag = name };
            b.Click += (_, _) => Go(name);
            _menu.Children.Add(b);
        }
        var nav = new Border { Width = 220, Padding = new Thickness(10, 14), BorderBrush = AppTheme.Border, BorderThickness = new Thickness(0, 0, 1, 0), Child = _menu };
        var scroll = new ScrollViewer { Content = new Border { Padding = new Thickness(32, 24, 32, 32), MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left, Child = _page } };
        Content = new DockPanel { Children = { nav, scroll } };
        DockPanel.SetDock(nav, Dock.Left);
        KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Escape) Close(); };
    }

    private string _current = "General";
    private void Repaint() { AppTheme.Glass(this, true); Go(_current); }

    public void Go(string name)
    {
        if (!_pages.ContainsKey(name)) name = "General";
        _current = name;
        foreach (var b in _menu.Children.OfType<Button>()) b.Classes.Set("on", (string?)b.Tag == name);
        _page.Opacity = 0; _page.Content = _pages[name]();
        Avalonia.Threading.Dispatcher.UIThread.Post(() => _page.Opacity = 1, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    // ---------------- Pieces ----------------

    private static StackPanel Page(string title, string? about, params Control[] parts)
    {
        var p = new StackPanel { Spacing = 0 };
        p.Children.Add(new TextBlock { Text = title, FontSize = 22, FontWeight = FontWeight.Bold });
        if (about is not null) p.Children.Add(new TextBlock { Text = about, FontSize = 13, Foreground = AppTheme.Text2, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });
        foreach (var part in parts) p.Children.Add(part);
        return p;
    }

    private static Control Section(string title, params Control[] rows)
    {
        var s = new StackPanel { Spacing = 10, Margin = new Thickness(0, 26, 0, 0) };
        s.Children.Add(new TextBlock { Text = title.ToUpperInvariant(), Classes = { "section" } });
        foreach (var r in rows) s.Children.Add(r);
        return new Border { BorderBrush = AppTheme.Border, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 0, 0, 20), Child = s };
    }

    /// <summary>A label (and a line under it) on the left, the control on the right.</summary>
    private static Control Row(string label, string? note, Control control)
    {
        var left = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap } } };
        if (note is not null) left.Children.Add(new TextBlock { Text = note, FontSize = 12, Foreground = AppTheme.Text3, TextWrapping = TextWrapping.Wrap });
        control.VerticalAlignment = VerticalAlignment.Center; control.Margin = new Thickness(16, 0, 0, 0);
        var d = new DockPanel { MinHeight = 40, Children = { control, left } };
        DockPanel.SetDock(control, Dock.Right);
        return d;
    }

    /// <summary>A segmented choice in a sunken track, like Dark / Light / Match system.</summary>
    private static Control Segments<T>(IEnumerable<(T Value, string Text)> options, T current, Action<T> changed)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        foreach (var (value, text) in options)
        {
            var b = new Button { Classes = { "tab" }, Content = text, MinHeight = 30 };
            b.Classes.Set("on", Equals(value, current));
            var v = value;
            b.Click += (_, _) => { foreach (var o in row.Children.OfType<Button>()) o.Classes.Set("on", o == b); changed(v); };
            row.Children.Add(b);
        }
        return new Border { Classes = { "track" }, Child = row };
    }

    private static ToggleSwitch Toggle(string name, bool value, Action<bool> changed)
    {
        var t = new ToggleSwitch { IsChecked = value, OnContent = null, OffContent = null, MinWidth = 0 };
        Avalonia.Automation.AutomationProperties.SetName(t, name);
        t.IsCheckedChanged += (_, _) => changed(t.IsChecked == true);
        return t;
    }

    private static ComboBox Choose<T>(IEnumerable<(T Value, string Text)> options, T current, Action<T> changed)
    {
        var list = options.ToList();
        var c = new ComboBox { ItemsSource = list.Select(o => o.Text).ToList(), SelectedIndex = Math.Max(0, list.FindIndex(o => Equals(o.Value, current))), MinWidth = 140 };
        c.SelectionChanged += (_, _) => { if (c.SelectedIndex >= 0) changed(list[c.SelectedIndex].Value); };
        return c;
    }

    private static void OpenFolder(string folder)
    {
        try { Directory.CreateDirectory(folder); System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { }
    }

    private static string Size(long bytes) => bytes >= 1e9 ? $"{bytes / 1e9:0.0} GB" : $"{bytes / 1e6:0} MB";

    // ---------------- Pages ----------------

    private Control General()
    {
        var s = AppSettings.Current;
        var theme = Segments([(AppTheme.Mode.Dark, "Dark"), (AppTheme.Mode.Light, "Light"), (AppTheme.Mode.System, "Match system")], AppTheme.Chosen, m =>
        {
            AppSettings.Change(x => x with { Theme = m.ToString() });
            AppTheme.Apply(m);
        });

        var folder = new TextBlock { Text = _main.Store.RootDirectory, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var path = new Border { Background = AppTheme.Sunken, BorderBrush = AppTheme.Border, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 0), Height = 40,
            Child = new DockPanel { Children = { new Border { Child = Ui.Icon(Icons.Folder, 16, AppTheme.Text3), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center }, folder } } };
        DockPanel.SetDock(((DockPanel)path.Child).Children[0], Dock.Left);
        var change = Ui.Button("Change…", () => ChangeFolderAsync(folder));
        var show = Ui.Button("Show in folder", () => OpenFolder(_main.Store.RootDirectory)); show.Classes.Add("ghost");
        var free = _main.Store.FreeSpace();
        var where = new DockPanel { Children = { Ui.Row(change, show), path } };
        DockPanel.SetDock(where.Children[0], Dock.Right); ((Control)where.Children[0]).Margin = new Thickness(8, 0, 0, 0);
        var whereNote = new TextBlock { Text = (free is { } f ? $"{Size(f)} free on this drive. " : "") + "Your recordings move with you when you change it.", FontSize = 12, Foreground = AppTheme.Text3 };

        var trash = Choose([(7, "7 days"), (30, "30 days"), (90, "90 days"), (0, "Never")], s.TrashDays, d => AppSettings.Change(x => x with { TrashDays = d }));

        var updateNote = (Updates.Version.StartsWith("poc-") ? $"You have {Updates.Version}." : "This is a development build.") + " Checks once a day; Showflow asks before updating.";
        var updateState = new TextBlock { FontSize = 12, Foreground = AppTheme.Text3, Text = updateNote, TextWrapping = TextWrapping.Wrap };
        Updates.Release? found = null;
        Button? check = null;
        check = Ui.Button("Check now", async () =>
        {
            if (found is { } ready) { await UpdateWindow.ShowAsync(_main, ready); return; }
            updateState.Text = "Checking…";
            try
            {
                found = await Updates.NewerAsync();
                AppSettings.Change(x => x with { LastUpdateCheck = DateTime.UtcNow });
                if (found is { } r) { updateState.Text = $"{r.Tag} is out."; check!.Content = $"Update to {r.Tag}…"; check.Classes.Remove("ghost"); check.Classes.Add("primary"); }
                else updateState.Text = Updates.Number(Updates.Version) == 0 ? "This is a development build, so there’s nothing to update." : $"You have the newest version ({Updates.Version}).";
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException) { updateState.Text = "Couldn’t reach GitHub. Try again when you’re online."; }
        });
        check.Classes.Add("ghost");
        var auto = Toggle("Check for updates", s.CheckForUpdates, v => AppSettings.Change(x => x with { CheckForUpdates = v }));
        var updates = new DockPanel { Children = { Ui.Row(check, auto), new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { new TextBlock { Text = "Check for updates" }, updateState } } } };
        DockPanel.SetDock(updates.Children[0], Dock.Right);

        return Page("General", null,
            Section("Appearance", Row("Theme", null, theme)),
            Section("Recordings folder", where, whereNote),
            Section("Trash", Row("Empty the Trash automatically after", null, trash)),
            Section("Updates", updates));
    }

    private async Task ChangeFolderAsync(TextBlock shown)
    {
        var picked = await StorageProvider.OpenFolderPickerAsync(new() { Title = "Where should recordings go?", AllowMultiple = false });
        if (picked.Count == 0 || picked[0].TryGetLocalPath() is not { } target) return;
        var from = _main.Store.RootDirectory;
        if (Path.GetFullPath(target).TrimEnd(Path.DirectorySeparatorChar) == Path.GetFullPath(from).TrimEnd(Path.DirectorySeparatorChar)) return;
        if (_main.Recorder.State is not Media.Capture.RecorderState.Idle) throw new InvalidOperationException("Stop recording before moving your recordings.");
        await Dialogs.Progress(this, "Moving your recordings", (progress, ct) => Task.Run(() => MoveAll(from, target, progress, ct), ct));
        AppSettings.Change(x => x with { RecordingsFolder = target });
        await _main.UseFolderAsync(target);
        shown.Text = target;
    }

    /// <summary>Moves every recording (and the Trash) into another folder, copying when it's on another drive.</summary>
    private static void MoveAll(string from, string to, IProgress<double> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(to);
        if (!Directory.Exists(from)) return;
        var folders = Directory.GetDirectories(from);
        for (var i = 0; i < folders.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var target = Path.Combine(to, Path.GetFileName(folders[i]));
            if (Directory.Exists(target)) continue; // already there: keep both copies rather than overwrite
            try { Directory.Move(folders[i], target); }
            catch (IOException) // another drive
            {
                CopyFolder(folders[i], target);
                Directory.Delete(folders[i], true);
            }
            progress.Report((i + 1.0) / folders.Length);
        }
    }
    private static void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)), true);
        foreach (var d in Directory.GetDirectories(from)) CopyFolder(d, Path.Combine(to, Path.GetFileName(d)));
    }

    private Control Recording()
    {
        var s = AppSettings.Current;
        return Page("Recording", "What a new recording starts with. You can also change these on the home screen.",
            Section("Picture",
                Row("Frame rate", "60 fps is smoother for fast scrolling, and the files are bigger.", Choose([(30, "30 fps"), (60, "60 fps"), (15, "15 fps")], s.FrameRate, v => AppSettings.Change(x => x with { FrameRate = v }))),
                Row("Quality", "High keeps small text sharp.", Choose([(true, "High"), (false, "Standard")], s.HighQuality, v => AppSettings.Change(x => x with { HighQuality = v }))),
                Row("Pointer", "Sharp leaves the pointer out of the picture and draws it fresh: crisp in zooms, and you can resize it, smooth it or hide it afterwards.",
                    Choose([(Media.Capture.PointerMode.Redrawn, "Sharp"), (Media.Capture.PointerMode.InVideo, "In the video"), (Media.Capture.PointerMode.Hidden, "Hidden")], HomeView.PointerSetting(s),
                        v => AppSettings.Change(x => x with { HidePointer = v == Media.Capture.PointerMode.Hidden, PointerInVideo = v == Media.Capture.PointerMode.InVideo }))),
                Row("Countdown", "Time to get ready after you press Start. Esc cancels it.", Choose([(3, "3 seconds"), (5, "5 seconds"), (0, "None")], s.Countdown, v => AppSettings.Change(x => x with { Countdown = v })))),
            Section("Keyboard",
                Media.Capture.ShortcutReader.Supported
                    ? Row("Show keyboard shortcuts in the video", "Shortcuts like Ctrl+S appear as key badges. Only keys held with Ctrl, Alt or the Windows key are noted, never ordinary typing or passwords.",
                        Toggle("Show keyboard shortcuts in the video", s.NoteShortcuts, v => AppSettings.Change(x => x with { NoteShortcuts = v })))
                    : new TextBlock { Text = "Showing keyboard shortcuts isn’t possible on Wayland: the desktop doesn’t let apps see the keyboard.", Foreground = AppTheme.Text3, FontSize = 13, TextWrapping = TextWrapping.Wrap }),
            Section("On Linux",
                Row("Explain the share window before it opens", "Your desktop asks what to share each time you record.", Toggle("Explain the share window", !s.SkipWaylandTip, v => AppSettings.Change(x => x with { SkipWaylandTip = !v })))));
    }

    /// <summary>
    /// The Shortcuts page, as designed: the recording shortcuts work from any app and can be changed (click one, press
    /// the new keys); the editor's keys are listed. Ctrl+/ opens this page anywhere in Showflow.
    /// </summary>
    private static Control Shortcuts()
    {
        var rows = new StackPanel();
        var names = new Dictionary<ShortcutAction, string> { [ShortcutAction.Record] = "Start or stop recording", [ShortcutAction.Pause] = "Pause or resume", [ShortcutAction.Region] = "Draw a region and record" };
        void Fill()
        {
            rows.Children.Clear();
            foreach (var action in Enum.GetValues<ShortcutAction>())
            {
                var note = new TextBlock { FontSize = 12, Foreground = AppTheme.WarningText, TextWrapping = TextWrapping.Wrap, IsVisible = false };
                var keys = GlobalShortcut.KeysFor(action);
                if (GlobalShortcut.Taken.Contains(action) && keys.Length > 0) { note.Text = $"{keys} is taken by another app. Pick different keys."; note.IsVisible = true; }
                var chip = new Button { Classes = { "secondary", "small" }, MinWidth = 120, Content = Chips(keys.Length > 0 ? keys : "Not set") };
                ToolTip.SetTip(chip, "Click, then press the new keys");
                var listening = false;
                chip.Click += (_, _) => { listening = true; chip.Content = new TextBlock { Text = "Press the new keys…  Esc to cancel", FontSize = 12, Foreground = AppTheme.Text2 }; chip.Focus(); };
                chip.LostFocus += (_, _) => { if (listening) { listening = false; Fill(); } };
                chip.KeyDown += (_, e) =>
                {
                    if (!listening) return;
                    e.Handled = true;
                    if (e.Key == Key.Escape) { listening = false; Fill(); return; }
                    if (e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin) return; // wait for the key itself
                    var name = e.Key switch
                    {
                        >= Key.A and <= Key.Z => e.Key.ToString(), >= Key.D0 and <= Key.D9 => ((int)(e.Key - Key.D0)).ToString(),
                        >= Key.NumPad0 and <= Key.NumPad9 => ((int)(e.Key - Key.NumPad0)).ToString(), >= Key.F1 and <= Key.F12 => e.Key.ToString(), _ => "?",
                    };
                    var m = e.KeyModifiers;
                    var combo = string.Join("+", new[] { m.HasFlag(KeyModifiers.Control) ? "Ctrl" : null, m.HasFlag(KeyModifiers.Alt) ? "Alt" : null, m.HasFlag(KeyModifiers.Meta) ? "Win" : null, m.HasFlag(KeyModifiers.Shift) ? "Shift" : null, name }.OfType<string>());
                    if (GlobalShortcut.Parse(combo) is null) { note.Text = "Hold Ctrl, Alt or the Windows key with a letter, a number or F1–F12."; note.IsVisible = true; return; }
                    if (Enum.GetValues<ShortcutAction>().FirstOrDefault(o => o != action && GlobalShortcut.KeysFor(o).Equals(combo, StringComparison.OrdinalIgnoreCase)) is var other && other != action && GlobalShortcut.KeysFor(other).Equals(combo, StringComparison.OrdinalIgnoreCase))
                    { note.Text = $"{combo} already does “{names[other]}”."; note.IsVisible = true; return; }
                    listening = false;
                    AppSettings.Change(x => x with { Shortcuts = new Dictionary<string, string>(x.Shortcuts) { [action.ToString()] = combo } });
                    GlobalShortcut.Apply();
                    Fill();
                };
                var clear = new Button { Classes = { "ghost", "icon", "small" }, Content = Ui.Icon(Icons.Close, 14), IsVisible = keys.Length > 0 && action != ShortcutAction.Record };
                ToolTip.SetTip(clear, "Turn this shortcut off");
                clear.Click += (_, _) => { AppSettings.Change(x => x with { Shortcuts = new Dictionary<string, string>(x.Shortcuts) { [action.ToString()] = "" } }); GlobalShortcut.Apply(); Fill(); };
                var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { clear, chip } };
                rows.Children.Add(new Border { BorderBrush = AppTheme.Border, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 8),
                    Child = new StackPanel { Spacing = 4, Children = { Row(names[action], null, right), note } } });
            }
        }
        Fill();
        GlobalShortcut.Changed += () => Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (rows.IsAttachedToVisualTree()) Fill(); });

        (string What, string Keys)[] editor =
        [
            ("Play or pause", "Space"), ("Split at playhead", "S"), ("Cut selection", "Delete"), ("Add marker", "M"), ("Tools: Box to Zoom", "1 – 7"),
            ("Undo", "Ctrl+Z"), ("Redo", "Ctrl+Y"), ("Duplicate", "Ctrl+D"), ("Export", "Ctrl+E"), ("Find", "Ctrl+F"), ("Settings", "Ctrl+,"), ("This list", "Ctrl+/"),
        ];
        var fixedRows = new StackPanel();
        foreach (var (what, keys) in editor)
            fixedRows.Children.Add(new Border { BorderBrush = AppTheme.Border, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 8), Child = Row(what, null, Chips(keys)) });

        var reset = Ui.Button("Reset all", () => { AppSettings.Change(x => x with { Shortcuts = [] }); GlobalShortcut.Apply(); Fill(); });
        var content = new StackPanel
        {
            Spacing = 16, Margin = new Thickness(0, 20, 0, 0),
            Children =
            {
                new DockPanel { Children = { reset, new TextBlock { Text = "Recording · works anywhere", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center } } },
                rows,
                new TextBlock { Text = "Editor", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 8, 0, 0) },
                fixedRows,
                new TextBlock { Text = "The editor’s keys can’t be changed yet.", FontSize = 12, Foreground = AppTheme.Text3 },
            },
        };
        DockPanel.SetDock(reset, Dock.Right);
        if (!GlobalShortcut.CanListenHere)
        {
            // Wayland: the desktop runs a command for each shortcut instead.
            var exe = $"\"{Environment.GetEnvironmentVariable("APPIMAGE") ?? Environment.ProcessPath}\"";
            var lines = string.Join("\n", Enum.GetValues<ShortcutAction>().Select(a => $"{names[a]}: {exe} {GlobalShortcut.Arguments[a]}"));
            var box = new TextBox { Text = lines, IsReadOnly = true, FontFamily = new FontFamily("monospace"), FontSize = 12, TextWrapping = TextWrapping.Wrap };
            var copy = Ui.Button("Copy commands", async () => { if (TopLevel.GetTopLevel(box)?.Clipboard is { } c) await c.SetTextAsync(lines); });
            content.Children.Insert(2, new Border
            {
                Classes = { "notice" }, Padding = new Thickness(14),
                Child = new StackPanel { Spacing = 8, Children = {
                    new TextBlock { Text = "On Linux, your desktop runs these", FontWeight = FontWeight.SemiBold },
                    new TextBlock { Text = "Wayland desktops don’t let apps listen for keys. In KDE: System Settings › Keyboard › Shortcuts › Add New › Command or Script, paste a command and set its keys. The keys above still work while Showflow is in front.", TextWrapping = TextWrapping.Wrap, FontSize = 13 },
                    box, copy } },
            });
        }
        return Page("Shortcuts", "Click a shortcut to change it. Ctrl+/ shows this list anywhere in Showflow.", content);
    }

    /// <summary>Keys shown as separate key caps, as designed: Ctrl  Shift  R.</summary>
    private static Control Chips(string keys)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        foreach (var k in keys.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).DefaultIfEmpty(keys))
            row.Children.Add(new Border { Classes = { "kbd" }, Background = AppTheme.Surface2, BorderBrush = AppTheme.BorderStrong, BorderThickness = new Thickness(1), Padding = new Thickness(7, 2),
                Child = new TextBlock { Text = k, FontSize = 12, FontWeight = FontWeight.SemiBold } });
        return row;
    }

    private static Control Speech()
    {
        var panel = new SpeechPanel { Width = double.NaN, Embedded = true };
        return Page("Speech", "Models run on this computer to write transcripts and captions. Nothing is uploaded. Bigger is more accurate but slower.", new Border { Margin = new Thickness(0, 16, 0, 0), Child = panel });
    }

    private static Control Assistant()
    {
        var panel = new AssistantPanel { Width = double.NaN, Embedded = true };
        return Page("AI helper", null, new Border { Margin = new Thickness(0, 4, 0, 0), Child = panel });
    }

    private Control Accessibility()
    {
        var s = AppSettings.Current;
        var motion = Segments([("System", "Match system"), ("On", "On"), ("Off", "Off")], s.ReduceMotion, v => { AppSettings.Change(x => x with { ReduceMotion = v }); Motion.Apply(); });
        var contrast = Toggle("High contrast", s.HighContrast, v =>
        {
            AppSettings.Change(x => x with { HighContrast = v });
            foreach (var w in new Window[] { _main, this }) w.Classes.Set("contrast", v);
        });
        var solid = Toggle("Reduce transparency", AppTheme.Solid, v => { AppTheme.Solid = v; _main.Repaint(); AppTheme.Glass(this, true); AppTheme.Apply(AppTheme.Chosen); });
        return Page("Accessibility", null,
            Section("Seeing",
                Row("High contrast", "Pure black and white, thick borders on every control, a yellow focus ring.", contrast),
                Row("Reduce transparency", "Solid windows and menus instead of glass.", solid)),
            Section("Motion",
                Row("Reduce motion", "No sliding or fading, no zoom previews while scrubbing, and the countdown numbers swap without scaling.", motion)),
            Section("Keyboard",
                new TextBlock { Text = "Tab moves through the screen in order; arrow keys move inside lists and the tool rail; Escape closes the top layer. Every action has a menu item or a shortcut.", TextWrapping = TextWrapping.Wrap, Foreground = AppTheme.Text2, FontSize = 13 }));
    }

    private Control Trash()
    {
        var list = new StackPanel { Spacing = 8, Margin = new Thickness(0, 18, 0, 0) };
        var summary = new TextBlock { FontSize = 13, Foreground = AppTheme.Text2, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
        var empty = new Button { Content = "Empty Trash…" }; empty.Classes.Add("danger");
        var head = new DockPanel { Children = { empty, new StackPanel { Children = { new TextBlock { Text = "Trash", FontSize = 22, FontWeight = FontWeight.Bold }, summary } } } };
        DockPanel.SetDock(empty, Dock.Right); empty.VerticalAlignment = VerticalAlignment.Top;
        var page = new StackPanel { Children = { head, list } };

        async Task Fill()
        {
            var items = await _main.Store.ListTrashAsync();
            var days = AppSettings.Current.TrashDays;
            summary.Text = items.Count == 0 ? "Nothing in the Trash. Recordings you move here can be restored until it’s emptied."
                : $"{items.Count} recording{(items.Count == 1 ? "" : "s")}, {Size(items.Sum(i => i.Bytes))}" + (days > 0 ? $". Emptied after {days} days." : ".");
            empty.IsEnabled = items.Count > 0;
            list.Children.Clear();
            foreach (var t in items)
            {
                var left = days > 0 ? Math.Max(0, days - (int)(DateTimeOffset.UtcNow - t.DeletedAt).TotalDays) : (int?)null;
                var restore = Ui.Button("Restore", async () =>
                {
                    _main.Store.Restore(t.Project.Id);
                    await _main.RefreshHomeAsync(); await Fill();
                    _main.Toast($"“{t.Project.Title}” is back in your recordings");
                });
                var when = (DateTime.Today - t.DeletedAt.LocalDateTime.Date).Days switch { 0 => "deleted today", 1 => "deleted yesterday", _ => $"deleted {t.DeletedAt.LocalDateTime:MMM d}" };
                var about = string.Join(", ", new[] { t.Project.Client is { Length: > 0 } c ? c : "No client", Core.Timeline.OutputDuration(t.Project).ToString(@"m\:ss"), when });
                var leftText = new TextBlock { Text = left is { } l ? $"{l} day{(l == 1 ? "" : "s")} left" : "", FontSize = 13, Foreground = left is <= 3 ? AppTheme.WarningText : AppTheme.Text3, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
                var right = new StackPanel { Orientation = Orientation.Horizontal, Children = { leftText, restore } };
                var info = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { new TextBlock { Text = t.Project.Title, FontWeight = FontWeight.SemiBold }, new TextBlock { Text = about, FontSize = 12, Foreground = AppTheme.Text3 } } };
                var row = new DockPanel { Children = { right, info } }; DockPanel.SetDock(right, Dock.Right);
                list.Children.Add(new Border { Classes = { "panel" }, Padding = new Thickness(16, 12), Child = row });
            }
        }
        empty.Click += async (_, _) => await Ui.Guard(empty, async () =>
        {
            var items = await _main.Store.ListTrashAsync();
            if (!await Dialogs.Confirm(this, "Empty the Trash?", $"{items.Count} recording{(items.Count == 1 ? "" : "s")} ({Size(items.Sum(i => i.Bytes))}) will be deleted for good.", "Delete for good", forGood: true)) return;
            _main.Store.EmptyTrash(); await Fill();
        });
        _ = Fill();
        return page;
    }

    private static Control About()
    {
        var mark = new Border { Width = 64, Height = 64, CornerRadius = new CornerRadius(16), Background = new SolidColorBrush(Color.Parse("#111113")), BorderBrush = AppTheme.BorderStrong, BorderThickness = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Left,
            Child = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(17), BorderBrush = Brushes.White, BorderThickness = new Thickness(4), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Child = new Avalonia.Controls.Shapes.Ellipse { Width = 12, Height = 12, Fill = new SolidColorBrush(Color.Parse("#E5342A")) } } };
        var whatsNew = Ui.Button("What’s new", () => Updates.OpenInBrowser(Updates.Releases));
        var licences = Ui.Button("Licences", () => Updates.OpenInBrowser("https://github.com/nickmackenzie1/showflow/blob/main/THIRD-PARTY.md"));
        return new StackPanel { Spacing = 10, Children =
        {
            mark, new TextBlock { Text = "Showflow", FontSize = 22, FontWeight = FontWeight.Bold, Margin = new Thickness(0, 6, 0, 0) },
            new TextBlock { Text = $"Version {Updates.Version}, {Updates.Platform}", Foreground = AppTheme.Text2 },
            new TextBlock { Text = "Record, edit and explain your screen. Everything stays on this computer.", Foreground = AppTheme.Text2, TextWrapping = TextWrapping.Wrap },
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 0), Children = { whatsNew, licences } },
        } };
    }
}

/// <summary>Reduce Motion: from the system or from Settings › Accessibility. Switches off fades and slides.</summary>
internal static class Motion
{
    public static bool Reduced { get; private set; }
    public static void Apply()
    {
        var setting = AppSettings.Current.ReduceMotion;
        Reduced = setting == "On" || (setting == "System" && SystemReducesMotion());
        if (Application.Current is { } app)
        {
            app.Resources["Motion.Fast"] = Reduced ? TimeSpan.Zero : TimeSpan.FromSeconds(0.12);
            app.Resources["Motion.Normal"] = Reduced ? TimeSpan.Zero : TimeSpan.FromSeconds(0.18);
        }
    }
    /// <summary>Windows' "Animation effects" switch; GNOME and KDE's "reduce animations". False when it can't be told.</summary>
    private static bool SystemReducesMotion()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var on = 1;
                return SystemParametersInfo(0x1042 /* SPI_GETCLIENTAREAANIMATION */, 0, ref on, 0) && on == 0;
            }
            if (Environment.GetEnvironmentVariable("SHOWFLOW_REDUCE_MOTION") == "1") return true;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
        return false;
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SystemParametersInfo(uint action, uint param, ref int value, uint winIni);
}
