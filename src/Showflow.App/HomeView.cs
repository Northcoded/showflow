using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Showflow.Core;
using Showflow.Media;
using Showflow.Media.Capture;
using Showflow.Storage;

namespace Showflow.App;

/// <summary>
/// The home window from the design: the record panel on the left, every recording on the right, with search,
/// client filters and sorting.
/// </summary>
internal sealed class HomeView : UserControl
{
    private static readonly AudioDevice NoMic = new("", "No microphone", false, false), NoSound = new("", "No computer sound", false, true);
    private readonly MainWindow _main;
    private readonly RowPicker<CaptureSource> _source;
    private readonly RowPicker<AudioDevice> _mic, _system;
    private readonly ToggleSwitch _micOn = Switch("Record the microphone"), _systemOn = Switch("Record computer sound");
    private readonly Button _screenKind, _windowKind, _regionKind;
    private readonly Button _record;
    private readonly TextBlock _disk = Ui.Text("", 12, color: Ui.Faint), _count = Ui.Text("", 13, color: Ui.Faint);
    private readonly Border _lowDisk = new() { Classes = { "notice" }, IsVisible = false };
    private readonly WrapPanel _cards = new() { ItemSpacing = 16, LineSpacing = 16 };
    private readonly WrapPanel _chips = new() { ItemSpacing = 8, LineSpacing = 8 };
    private readonly TextBox _search = new() { Watermark = "Search", Width = 200, Padding = new Thickness(34, 8, 10, 8) };
    private readonly Button _sort;
    private readonly Control _emptyState, _noMatch;
    private readonly ScrollViewer _scroll;
    private IReadOnlyList<CaptureSource> _sources = [];
    private IReadOnlyList<RecordingProject> _projects = [];
    private string? _client;
    private bool _starting;
    private readonly TextBlock _recordKeys = new() { Text = GlobalShortcut.KeysFor(ShortcutAction.Record), FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White };
    private readonly MicMeter _meter;
    private readonly RowPicker<CameraDevice> _camera;
    private readonly ToggleSwitch _cameraOn = Switch("Record the camera");
    private readonly StackPanel _cameraOptions;

    private void SaveCamera() => AppSettings.Change(x => x with { Camera = _cameraOn.IsChecked == true ? _camera.Selected?.Id ?? "" : "" });

    /// <summary>A label and a row of small choices, one lit.</summary>
    private static Control Choice<T>(string label, (T Value, string Text)[] options, T current, Action<T> changed) where T : notnull
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3 };
        var buttons = new List<Button>();
        foreach (var (value, text) in options)
        {
            var b = new Button { Content = text, Classes = { "tab", "small" }, MinWidth = 36, HorizontalContentAlignment = HorizontalAlignment.Center };
            b.Classes.Set("on", Equals(value, current));
            b.Click += (_, _) => { foreach (var o in buttons) o.Classes.Set("on", o == b); changed(value); };
            buttons.Add(b); row.Children.Add(b);
        }
        var d = new DockPanel { Children = { new TextBlock { Text = label, Width = 58, FontSize = 13, Foreground = Ui.Dim, VerticalAlignment = VerticalAlignment.Center }, new Border { Classes = { "track" }, Child = row, HorizontalAlignment = HorizontalAlignment.Left } } };
        DockPanel.SetDock(d.Children[0], Dock.Left);
        return d;
    }
    private readonly TextBlock _micNote;
    private readonly DispatcherTimer _levelTimer;
    private MicLevel? _level;
    private string? _listening;

    /// <summary>Listens to the chosen microphone for the meter while home is showing and nothing is recording.</summary>
    private void Listen()
    {
        var mic = _micOn.IsChecked == true && this.IsAttachedToVisualTree() && !_main.Recorder.IsBusy ? _mic.Selected : null;
        if (mic?.Id == _listening) return;
        _level?.Dispose(); _level = null; _listening = mic?.Id;
        _meter.Show(null);
        _meter.IsVisible = _mic.Items.Any();
        _micNote.IsVisible = _micOn.IsChecked != true && _mic.Items.Any();
        _micNote.Text = "Not recording the microphone."; _micNote.Foreground = Ui.Dim;
        if (mic is null) { _levelTimer.Stop(); return; }
        try { _level = new MicLevel(mic); _levelTimer.Start(); }
        catch (Exception e) when (e is not OutOfMemoryException) { _listening = null; } // a help, never a blocker
    }

    public HomeView(MainWindow main)
    {
        _main = main;
        var s = AppSettings.Current;

        // ---- The record panel ----
        _screenKind = KindButton(Icons.Monitor, "Screen"); _windowKind = KindButton(Icons.Window, "Window"); _regionKind = KindButton(Icons.Region, "Region");
        _screenKind.Click += (_, _) => SetKind("Screen"); _windowKind.Click += (_, _) => SetKind("Window"); _regionKind.Click += (_, _) => SetKind("Region");
        ToolTip.SetTip(_regionKind, "Record part of a screen: you draw a box when you start");
        var kinds = new Grid { ColumnDefinitions = new("*,*,*"), ColumnSpacing = 3, Children = { _screenKind, _windowKind, _regionKind } };
        Grid.SetColumn(_windowKind, 1); Grid.SetColumn(_regionKind, 2);

        _source = new RowPicker<CaptureSource>(Icons.Monitor, "Display", c => c.Name) { Tall = true };
        _mic = new RowPicker<AudioDevice>(Icons.Mic, "Microphone", a => a.Name) { Tall = true };
        _system = new RowPicker<AudioDevice>(Icons.Speaker, "Computer sound", a => a.Name) { Tall = true };
        _micOn.IsCheckedChanged += (_, _) => { _mic.Dimmed = _micOn.IsChecked != true; SaveAudio(); };
        _systemOn.IsCheckedChanged += (_, _) => { _system.Dimmed = _systemOn.IsChecked != true; SaveAudio(); };
        _mic.Changed += _ => SaveAudio(); _system.Changed += _ => SaveAudio();
        // The live meter in the microphone row (designed), and a short note under it only when something's off.
        _meter = new MicMeter { Margin = new Thickness(8, 0) };
        _micNote = new TextBlock { FontSize = 12, LineHeight = 17, Margin = new Thickness(46, -4, 12, 8), TextWrapping = TextWrapping.Wrap, IsVisible = false };
        var micLine = new DockPanel { Children = { _micOn, _meter, _mic } };
        DockPanel.SetDock(_micOn, Dock.Right); DockPanel.SetDock(_meter, Dock.Right);
        var micRow = new StackPanel { Children = { micLine, _micNote } };
        // The camera, as designed: a fourth row, and its bubble's shape, size and corner when it's on.
        _camera = new RowPicker<CameraDevice>(Icons.Camera, "Camera", c => c.Name) { Tall = true };
        _camera.Changed += _ => SaveCamera(); _cameraOn.IsCheckedChanged += (_, _) => { _camera.Dimmed = _cameraOn.IsChecked != true; _cameraOptions.IsVisible = _cameraOn.IsChecked == true; SaveCamera(); };
        _cameraOptions = new StackPanel { Spacing = 8, Margin = new Thickness(46, 0, 12, 10), IsVisible = false,
            Children =
            {
                Choice("Shape", [(CameraShape.Circle, "Circle"), (CameraShape.Rounded, "Rounded")], s.CameraShape, v => AppSettings.Change(x => x with { CameraShape = v })),
                Choice("Size", [(CameraSize.Small, "S"), (CameraSize.Medium, "M"), (CameraSize.Large, "L")], s.CameraSize, v => AppSettings.Change(x => x with { CameraSize = v })),
                Choice("Corner", [(Corner.TopLeft, "↖"), (Corner.TopRight, "↗"), (Corner.BottomLeft, "↙"), (Corner.BottomRight, "↘")], s.CameraCorner, v => AppSettings.Change(x => x with { CameraCorner = v })),
                new TextBlock { Text = "The bubble is recorded separately, so you can move, resize or hide it later in the editor.", FontSize = 12, Foreground = Ui.Faint, TextWrapping = TextWrapping.Wrap },
            } };
        var cameraRow = new StackPanel { Children = { WithSwitch(_camera, _cameraOn), _cameraOptions } };
        var devices = Group(_source, micRow, WithSwitch(_system, _systemOn), cameraRow);
        _micOn.IsCheckedChanged += (_, _) => Listen();
        _mic.Changed += _ => Listen();
        AttachedToVisualTree += (_, _) => Listen();
        DetachedFromVisualTree += (_, _) => { _level?.Dispose(); _level = null; };
        _levelTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Normal, (_, _) =>
        {
            if (_level is null) return;
            _meter.Show(_level.Current);
            var advice = _meter.Advice;
            _micNote.IsVisible = advice is not null;
            if (advice is not null) { _micNote.Text = advice; _micNote.Foreground = new SolidColorBrush(Color.Parse("#FFC56B")); }
        });

        var fps = new RowPicker<int>(null, "Frame rate", v => $"{v} fps") { Items = [30, 60, 15], Selected = s.FrameRate, Inline = true };
        fps.Changed += v => AppSettings.Change(x => x with { FrameRate = v });
        var pointer = new RowPicker<PointerMode>(null, "Pointer", PointerName) { Items = [PointerMode.Redrawn, PointerMode.InVideo, PointerMode.Hidden], Selected = PointerSetting(s), Inline = true };
        pointer.Changed += v => AppSettings.Change(x => x with { HidePointer = v == PointerMode.Hidden, PointerInVideo = v == PointerMode.InVideo });
        var quality = new RowPicker<bool>(null, "Quality", v => v ? "High" : "Standard") { Items = [true, false], Selected = s.HighQuality, Inline = true };
        quality.Changed += v => { AppSettings.Change(x => x with { HighQuality = v }); ShowDisk(); };
        var options = Group(fps, pointer, quality);

        var dot = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(13), BorderBrush = Brushes.White, BorderThickness = new Thickness(2.5), VerticalAlignment = VerticalAlignment.Center,
            Child = new Avalonia.Controls.Shapes.Ellipse { Width = 12, Height = 12, Fill = Brushes.White } };
        var key = new Border { Classes = { "kbd" }, Background = new SolidColorBrush(Colors.White, 0.18), VerticalAlignment = VerticalAlignment.Center, Child = _recordKeys };
        var label = new TextBlock { Text = "Start recording", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0), FontSize = 18, FontWeight = FontWeight.Bold, Foreground = Brushes.White };
        var inside = new DockPanel { Children = { dot, key, label } };
        DockPanel.SetDock(dot, Dock.Left); DockPanel.SetDock(key, Dock.Right);
        _record = new Button { Classes = { "record" }, Content = inside, Margin = new Thickness(0, 4, 0, 0) };
        ToolTip.SetTip(_record, "Start recording  Ctrl+Shift+R");
        Avalonia.Automation.AutomationProperties.SetName(_record, "Start recording, Ctrl+Shift+R");
        _record.Click += async (_, _) => await Ui.Guard(_record, StartAsync);

        var diskLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { Ui.Icon(Icons.Drive, 15, Ui.Faint), _disk } };
        var panelTop = new StackPanel { Spacing = 12, Children = { Section("Record"), new Border { Classes = { "track" }, Child = kinds }, devices, options, _lowDisk } };
        // Start recording stays in view at the bottom, however many options are open above it.
        var bottom = new StackPanel { Spacing = 12, Children = { _record, diskLine } };
        _record.Margin = new Thickness(0);
        var panel = new DockPanel { Margin = new Thickness(20, 18, 20, 18) };
        DockPanel.SetDock(bottom, Dock.Bottom); panel.Children.Add(bottom); panel.Children.Add(new ScrollViewer { Content = panelTop, Margin = new Thickness(0, 0, 0, 12) });
        var left = new Border { Width = 352, BorderBrush = AppTheme.Border, BorderThickness = new Thickness(0, 0, 1, 0), Child = panel };

        // ---- The recordings ----
        var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { new TextBlock { Text = "Recordings", FontSize = 28, FontWeight = FontWeight.Bold }, _count } };
        _count.VerticalAlignment = VerticalAlignment.Bottom; _count.Margin = new Thickness(0, 0, 0, 5);
        var magnifier = Ui.Icon(Icons.Search, 16, Ui.Faint); magnifier.Margin = new Thickness(12, 0, 0, 0); magnifier.HorizontalAlignment = HorizontalAlignment.Left; magnifier.IsHitTestVisible = false;
        _search.TextChanged += (_, _) => ShowCards();
        Avalonia.Automation.AutomationProperties.SetName(_search, "Search recordings");
        var open = Ui.Menu(new Button { Content = Ui.IconText(Icons.Import, "Open", down: true) },
            Ui.Item(Icons.Video, "Import a video…", ImportVideoAsync, "Ctrl+I"), Ui.Item(Icons.Package, "Open a project…", OpenPackageAsync, "Ctrl+O"));
        ((MenuFlyout)open.Flyout!).Placement = PlacementMode.BottomEdgeAlignedRight;
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new Panel { Children = { _search, magnifier } }, open } };
        var top = new DockPanel { Children = { tools, title } }; DockPanel.SetDock(tools, Dock.Right);

        _sort = new Button { Classes = { "ghost", "small" } };
        _sort.Flyout = SortMenu();
        ShowSort();
        var filters = new DockPanel { Margin = new Thickness(0, 16, 0, 16), Children = { _sort, _chips } }; DockPanel.SetDock(_sort, Dock.Right);

        _emptyState = EmptyState();
        _noMatch = Ui.Text("No recordings match. Try another word or client.", 14, color: Ui.Dim);
        _noMatch.IsVisible = false;
        _scroll = new ScrollViewer { Content = new StackPanel { Children = { _cards, _noMatch } } };
        _scroll.SizeChanged += (_, _) => Layout();
        var right = new DockPanel { Margin = new Thickness(28, 22, 28, 0) };
        DockPanel.SetDock(top, Dock.Top); DockPanel.SetDock(filters, Dock.Top);
        right.Children.AddRange([top, filters, new Panel { Children = { _scroll, _emptyState } }]);

        var body = new DockPanel { Children = { left, right } }; DockPanel.SetDock(left, Dock.Left);
        Content = new DockPanel { Children = { _main.TitleBar(), body } };
        DockPanel.SetDock((Control)((DockPanel)Content).Children[0], Dock.Top);

        SetKind(s.CaptureKind, save: false);
        ShowDisk();
        AttachedToVisualTree += async (_, _) => { await RefreshDevicesAsync(); ShowDisk(); };
        // A microphone plugged in meanwhile is simply there when the window is used again.
        main.Activated += async (_, _) => { if (IsEffectivelyVisible && !_starting) await RefreshDevicesAsync(); };
        // In Showflow the record shortcut works even where it can't be registered for other apps.
        GlobalShortcut.Changed += () => Dispatcher.UIThread.Post(BindRecordKeys);
        BindRecordKeys();
        KeyBindings.Add(new KeyBinding { Gesture = KeyGesture.Parse("Ctrl+I"), Command = new Command(() => _ = Ui.Guard(open, ImportVideoAsync)) });
        KeyBindings.Add(new KeyBinding { Gesture = KeyGesture.Parse("Ctrl+O"), Command = new Command(() => _ = Ui.Guard(open, OpenPackageAsync)) });
        KeyBindings.Add(new KeyBinding { Gesture = KeyGesture.Parse("Ctrl+F"), Command = new Command(() => _search.Focus()) });
    }

    // ---------------- Record panel ----------------

    internal static string PointerName(PointerMode m) => m switch { PointerMode.Redrawn => "Sharp", PointerMode.InVideo => "In the video", _ => "Hidden" };
    internal static PointerMode PointerSetting(AppSettings s) => s.HidePointer ? PointerMode.Hidden : s.PointerInVideo ? PointerMode.InVideo : PointerMode.Redrawn;

    private static TextBlock Section(string text) => new() { Text = text.ToUpperInvariant(), Classes = { "section" } };
    private static ToggleSwitch Switch(string name)
    {
        var t = new ToggleSwitch { OnContent = null, OffContent = null, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
        Avalonia.Automation.AutomationProperties.SetName(t, name);
        return t;
    }
    private static Control WithSwitch(Control row, ToggleSwitch toggle)
    {
        var d = new DockPanel { Children = { toggle, row } }; DockPanel.SetDock(toggle, Dock.Right);
        return d;
    }
    private static Border Group(params Control[] rows)
    {
        var list = new StackPanel();
        for (var i = 0; i < rows.Length; i++)
        {
            if (i > 0) list.Children.Add(new Border { Height = 1, Background = AppTheme.Border, Margin = new Thickness(10, 2) });
            list.Children.Add(rows[i]);
        }
        return new Border { Classes = { "group" }, Child = list };
    }
    private static Button KindButton(string icon, string text)
    {
        var b = new Button { Classes = { "tab" }, Height = 56, HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = new StackPanel { Spacing = 4, Children = { Ui.Icon(icon, 20), new TextBlock { Text = text, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center } } } };
        ((StackPanel)b.Content).Children[0].HorizontalAlignment = HorizontalAlignment.Center;
        return b;
    }

    private void SetKind(string kind, bool save = true)
    {
        kind = kind is "Window" or "Region" ? kind : "Screen";
        _screenKind.Classes.Set("on", kind == "Screen"); _windowKind.Classes.Set("on", kind == "Window"); _regionKind.Classes.Set("on", kind == "Region");
        if (save) AppSettings.Change(x => x with { CaptureKind = kind });
        _source.Caption = kind switch { "Window" => "Window", "Region" => "Region on", _ => "Display" };
        _source.Icon = kind switch { "Window" => Icons.Window, "Region" => Icons.Region, _ => Icons.Monitor };
        ShowSources();
    }

    private void ShowSources()
    {
        var kind = AppSettings.Current.CaptureKind == "Window" ? SourceKind.Window : SourceKind.Monitor;
        var list = _sources.Where(x => x.Kind == kind).ToList();
        var before = _source.Selected;
        _source.Items = list;
        _source.Selected = before is not null && list.Contains(before) ? before : list.FirstOrDefault();
        _source.Empty = kind == SourceKind.Window ? "No windows found" : "No screen found";
        _record.IsEnabled = _source.Selected is not null;
    }

    private void SaveAudio() => AppSettings.Change(x => x with
    {
        Microphone = _micOn.IsChecked == true ? _mic.Selected?.Id ?? "" : "",
        SystemAudio = _systemOn.IsChecked == true ? _system.Selected?.Id ?? "" : "",
    });

    private void ShowDisk()
    {
        var free = _main.Store.FreeSpace();
        if (free is null) { _disk.Text = ""; _lowDisk.IsVisible = false; return; }
        var gbPerHour = AppSettings.Current.HighQuality ? 5.0 : 2.0; // what a busy screen typically takes
        var hours = free.Value / 1e9 / gbPerHour;
        var at = AppSettings.Current.HighQuality ? "High" : "Standard";
        var size = free.Value >= 10e9 ? $"{free.Value / 1e9:0} GB" : $"{free.Value / 1e9:0.0} GB";
        var time = hours >= 2 ? $"about {Math.Floor(hours):0} hours" : $"about {Math.Max(0, Math.Floor(hours * 60)):0} min";
        _disk.Text = $"{size} free, {time} at {at}";
        _lowDisk.IsVisible = hours < 0.5;
        if (_lowDisk.IsVisible)
            _lowDisk.Child = new DockPanel
            {
                Children =
                {
                    new Border { Child = Ui.Icon(Icons.Warning, 18, AppTheme.WarningText), Margin = new Thickness(0, 1, 10, 0), VerticalAlignment = VerticalAlignment.Top },
                    new StackPanel { Spacing = 2, Children = { new TextBlock { Text = $"{size} free, {time} at {at}", FontWeight = FontWeight.SemiBold }, new TextBlock { Text = "Empty the Trash or lower the quality to record longer.", TextWrapping = TextWrapping.Wrap, FontSize = 13 } } },
                }
            };
        if (_lowDisk.Child is DockPanel d) DockPanel.SetDock(d.Children[0], Dock.Left);
    }

    private async Task RefreshDevicesAsync()
    {
        var s = AppSettings.Current;
        _sources = await Task.Run(CaptureSources.List);
        ShowSources();
        IReadOnlyList<AudioDevice> audio = [];
        try { audio = await CaptureSources.ListAudioAsync(); } catch (Exception e) { _main.Toast("Sound devices could not be listed: " + e.Message); }
        var mics = audio.Where(a => !a.IsSystemAudio).ToList();
        var outs = audio.Where(a => a.IsSystemAudio).ToList();
        _mic.Items = mics; _system.Items = outs;
        _listening = "refresh"; // the list changed: listen again (or hide the meter)
        _mic.Empty = "No microphone found"; _system.Empty = "Not available";
        if (_mic.Selected is null || !mics.Contains(_mic.Selected)) _mic.Selected = mics.FirstOrDefault(a => a.Id == s.Microphone) ?? mics.FirstOrDefault(a => a.IsDefault) ?? mics.FirstOrDefault();
        if (_system.Selected is null || !outs.Contains(_system.Selected)) _system.Selected = outs.FirstOrDefault(a => a.Id == s.SystemAudio) ?? outs.FirstOrDefault(a => a.IsDefault) ?? outs.FirstOrDefault();
        _micOn.IsChecked = mics.Count > 0 && s.Microphone != "";
        _systemOn.IsChecked = outs.Count > 0 && s.SystemAudio is { Length: > 0 };
        _micOn.IsEnabled = mics.Count > 0; _systemOn.IsEnabled = outs.Count > 0;
        Listen();
        var cameras = await CameraFeed.ListAsync();
        _camera.Items = cameras; _camera.Empty = "No camera found";
        if (_camera.Selected is null || !cameras.Contains(_camera.Selected)) _camera.Selected = cameras.FirstOrDefault(c => c.Id == s.Camera) ?? cameras.FirstOrDefault();
        _cameraOn.IsChecked = cameras.Count > 0 && s.Camera is { Length: > 0 }; _cameraOn.IsEnabled = cameras.Count > 0;
        _camera.Dimmed = _cameraOn.IsChecked != true; _cameraOptions.IsVisible = _cameraOn.IsChecked == true;
    }

    private KeyBinding? _recordBinding;
    private void BindRecordKeys()
    {
        var keys = GlobalShortcut.KeysFor(ShortcutAction.Record);
        _recordKeys.Text = keys.Length > 0 ? keys : "—";
        if (_recordBinding is not null) KeyBindings.Remove(_recordBinding);
        _recordBinding = null;
        try { if (keys.Length > 0) KeyBindings.Add(_recordBinding = new KeyBinding { Gesture = KeyGesture.Parse(keys), Command = new Command(() => { if (_record.IsEnabled) _ = Ui.Guard(_record, StartAsync); }) }); }
        catch (ArgumentException) { }
    }

    /// <summary>Starts recording with what's chosen here, as Start recording does: from the shortcut in any app.</summary>
    public Task StartFromShortcutAsync(bool region = false) => _record.IsEnabled && !_starting ? Ui.Guard(_record, () => StartAsync(region)) : Task.CompletedTask;

    private Task StartAsync() => StartAsync(false);

    private async Task StartAsync(bool region)
    {
        if (_source.Selected is not { } chosen) throw new InvalidOperationException("Choose what to record first.");
        var source = chosen;
        AreaRect? area = null;
        if (region && _source.Selected?.Kind != SourceKind.Monitor) source = _sources.FirstOrDefault(x => x.Kind == SourceKind.Monitor) ?? source;
        if (region || AppSettings.Current.CaptureKind == "Region")
        {
            var s0 = AppSettings.Current;
            var last = s0.AreaWidth > 0 ? new AreaRect(s0.AreaX, s0.AreaY, s0.AreaWidth, s0.AreaHeight) : null;
            if (TopLevel.GetTopLevel(this) is not Window owner || await AreaPicker.PickAsync(owner, source, last) is not { } picked) return;
            area = picked;
            AppSettings.Change(x => x with { AreaX = picked.X, AreaY = picked.Y, AreaWidth = picked.Width, AreaHeight = picked.Height });
        }
        var mic = _micOn.IsChecked == true ? _mic.Selected : null;
        var system = _systemOn.IsChecked == true ? _system.Selected : null;
        var s = AppSettings.Current;
        _starting = true; Trace.Mark("record pressed");
        _level?.Dispose(); _level = null; _listening = null; _levelTimer.Stop(); // the bar listens while recording
        try
        {
            await _main.RecordAsync(new RecordingOptions(source)
            {
                Microphone = mic, SystemAudio = system, FrameRate = s.FrameRate, HighQuality = s.HighQuality, Shortcuts = s.NoteShortcuts, Area = area,
                Camera = _cameraOn.IsChecked == true ? _camera.Selected : null, CameraStyle = new CameraStyle { Shape = s.CameraShape, Size = s.CameraSize, Corner = s.CameraCorner },
                Pointer = s.HidePointer ? PointerMode.Hidden : s.PointerInVideo ? PointerMode.InVideo : PointerMode.Redrawn
            });
        }
        finally { _starting = false; Listen(); }
    }

    // ---------------- Recordings ----------------

    public async Task RefreshAsync()
    {
        _projects = await _main.Store.ListAsync();
        var clients = _projects.Select(p => p.Client?.Trim()).OfType<string>().Where(c => c.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (_client is not null && !clients.Contains(_client, StringComparer.OrdinalIgnoreCase)) _client = null;
        _chips.Children.Clear();
        if (clients.Count > 0)
        {
            _chips.Children.Add(Chip("All clients", null));
            foreach (var c in clients) _chips.Children.Add(Chip(c, c));
        }
        ShowCards();
        ShowDisk();
    }

    private Button Chip(string text, string? client)
    {
        var b = new Button { Classes = { "chip" }, Content = text };
        b.Classes.Set("on", string.Equals(_client, client, StringComparison.OrdinalIgnoreCase));
        b.Click += (_, _) => { _client = client; foreach (var c in _chips.Children.OfType<Button>()) c.Classes.Set("on", c == b); ShowCards(); };
        return b;
    }

    private static readonly (string Key, string Name)[] Sorts = [("newest", "Newest first"), ("oldest", "Oldest first"), ("name", "Name"), ("longest", "Longest first")];
    private MenuFlyout SortMenu()
    {
        var f = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        foreach (var (k, n) in Sorts) f.Items.Add(Ui.Item(Icons.Sort, n, () => { AppSettings.Change(x => x with { SortBy = k }); ShowSort(); ShowCards(); }));
        return f;
    }
    private void ShowSort() => _sort.Content = Ui.IconText(Icons.Sort, Sorts.FirstOrDefault(x => x.Key == AppSettings.Current.SortBy).Name ?? "Newest first");

    private void ShowCards()
    {
        var words = (_search.Text ?? "").Trim();
        IEnumerable<RecordingProject> shown = _projects;
        if (_client is not null) shown = shown.Where(p => string.Equals(p.Client?.Trim(), _client, StringComparison.OrdinalIgnoreCase));
        if (words.Length > 0) shown = shown.Where(p => p.Title.Contains(words, StringComparison.OrdinalIgnoreCase) || (p.Client ?? "").Contains(words, StringComparison.OrdinalIgnoreCase));
        shown = AppSettings.Current.SortBy switch
        {
            "oldest" => shown.OrderBy(p => p.CreatedAt),
            "name" => shown.OrderBy(p => p.Title, StringComparer.CurrentCultureIgnoreCase),
            "longest" => shown.OrderByDescending(p => Timeline.OutputDuration(p)),
            _ => shown.OrderByDescending(p => p.CreatedAt),
        };
        var list = shown.ToList();
        _cards.Children.Clear();
        foreach (var p in list) _cards.Children.Add(Card(p));
        _count.Text = _projects.Count == 0 ? "" : list.Count == _projects.Count ? $"{_projects.Count}" : $"{list.Count} of {_projects.Count}";
        _emptyState.IsVisible = _projects.Count == 0;
        _scroll.IsVisible = _projects.Count > 0;
        _noMatch.IsVisible = _projects.Count > 0 && list.Count == 0;
        _search.IsVisible = _sort.IsVisible = _projects.Count > 0;
        Layout();
    }

    /// <summary>Cards are at least 220 wide and share the row: 2 columns at the smallest window, up to 5 on a big screen.</summary>
    private void Layout()
    {
        var width = _scroll.Bounds.Width - 4;
        if (width <= 0) return;
        const double gap = 16, min = 220;
        var columns = Math.Clamp((int)((width + gap) / (min + gap)), 1, 5);
        var w = Math.Floor((width - gap * (columns - 1)) / columns);
        foreach (var c in _cards.Children) c.Width = w;
    }

    private static string When(DateTimeOffset t)
    {
        var d = t.LocalDateTime; var days = (DateTime.Today - d.Date).Days;
        return days switch { 0 => "Today", 1 => "Yesterday", _ when d.Year == DateTime.Today.Year => $"{d:MMM d}", _ => $"{d:MMM d, yyyy}" };
    }
    private static string Length(TimeSpan d) => d.TotalHours >= 1 ? d.ToString(@"h\:mm\:ss") : d.ToString(@"m\:ss");

    private Control Card(RecordingProject p)
    {
        var ready = p.State == ProjectState.Ready;
        var image = new Image { Stretch = Stretch.UniformToFill };
        var picture = new Border { CornerRadius = new CornerRadius(7), ClipToBounds = true, Background = AppTheme.Sunken, Child = image };
        var length = new Border { Classes = { "badge" }, Margin = new Thickness(7), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Child = new TextBlock { Text = Length(Timeline.OutputDuration(p)), FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White, FontFeatures = Ui.Digits }, IsVisible = p.Duration > TimeSpan.Zero };
        var frame = new Panel { Children = { picture, length } };
        var title = new TextBlock { Text = p.Title, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        var about = new TextBlock { Text = ready ? string.Join(", ", new[] { p.Client?.Trim(), When(p.CreatedAt) }.Where(x => !string.IsNullOrEmpty(x))) : "Couldn’t be recovered", FontSize = 12, Foreground = Ui.Faint, TextTrimming = TextTrimming.CharacterEllipsis };
        var more = new Button { Classes = { "ghost", "icon", "small" }, Content = Ui.Icon(Icons.More, 18), VerticalAlignment = VerticalAlignment.Center };
        Avalonia.Automation.AutomationProperties.SetName(more, "More for " + p.Title);
        ToolTip.SetTip(more, "More");
        more.Flyout = CardMenu(p);
        var text = new DockPanel { Margin = new Thickness(4, 10, 0, 2), Children = { more, new StackPanel { Spacing = 2, Children = { title, about } } } };
        DockPanel.SetDock(more, Dock.Right);
        var card = new Button { Classes = { "card" }, ContextFlyout = CardMenu(p), Content = new StackPanel { Margin = new Thickness(8), Children = { frame, text } } };
        Avalonia.Automation.AutomationProperties.SetName(card, $"{p.Title}, {about.Text}, {(length.Child is TextBlock l ? l.Text : "")}");
        card.SizeChanged += (_, _) => picture.Height = Math.Max(60, (card.Bounds.Width - 16) * 9 / 16);
        card.Click += async (_, _) => { if (ready) await Ui.Guard(card, () => _main.OpenProjectAsync(p)); };
        card.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.F2) { e.Handled = true; await RenameAsync(p); }
            else if (e.Key == Key.Delete) { e.Handled = true; await TrashAsync(p); }
        };
        if (ready) _ = LoadPictureAsync(p, image);
        return card;
    }

    private MenuFlyout CardMenu(RecordingProject p)
    {
        var trash = Ui.Item(Icons.Trash, "Move to Trash", () => TrashAsync(p), "Delete"); trash.Classes.Add("danger");
        var f = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        f.Items.Add(Ui.Item(Icons.Pencil, "Rename", () => RenameAsync(p), "F2"));
        f.Items.Add(Ui.Item(Icons.Copy, "Duplicate", async () => { await _main.Store.DuplicateAsync(p); await RefreshAsync(); }, "Ctrl+D"));
        f.Items.Add(Ui.Item(Icons.Package, "Export project…", () => ExportPackageAsync(p), "Ctrl+E"));
        f.Items.Add(new Separator());
        f.Items.Add(trash);
        return f;
    }

    private async Task RenameAsync(RecordingProject p)
    {
        if (await Dialogs.Ask(this, "Rename recording", "Name", p.Title, "Rename") is not { } name || name == p.Title) return;
        await _main.Store.SaveAsync(p with { Title = name });
        await RefreshAsync();
    }

    /// <summary>Moving to the Trash needs no confirm, because it can be undone.</summary>
    private async Task TrashAsync(RecordingProject p)
    {
        _main.Store.MoveToTrash(p.Id);
        await RefreshAsync();
        _main.Toast($"“{p.Title}” moved to Trash", "Undo", async () => { _main.Store.Restore(p.Id); await RefreshAsync(); });
    }

    private async Task ExportPackageAsync(RecordingProject p)
    {
        var file = await TopLevel.GetTopLevel(this)!.StorageProvider.SaveFilePickerAsync(new() { Title = "Export project", SuggestedFileName = p.Title + ".showflow", DefaultExtension = "showflow", FileTypeChoices = [new("Showflow project") { Patterns = ["*.showflow"] }] });
        if (file?.TryGetLocalPath() is not { } path) return;
        await _main.Store.ExportPackageAsync(p, path);
        _main.Toast("Project exported. Open it in Showflow on another computer to carry on.");
    }

    private Control EmptyState()
    {
        var tile = new Border { Width = 108, Height = 72, CornerRadius = new CornerRadius(12), Background = AppTheme.Surface2, BorderBrush = AppTheme.BorderStrong, BorderThickness = new Thickness(1),
            Child = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(13), BorderBrush = AppTheme.Text, BorderThickness = new Thickness(2), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Child = new Avalonia.Controls.Shapes.Ellipse { Width = 10, Height = 10, Fill = AppTheme.Record } } };
        var back = new Border { Width = 96, Height = 64, CornerRadius = new CornerRadius(12), Background = AppTheme.Surface1, BorderBrush = AppTheme.Border, BorderThickness = new Thickness(1), RenderTransform = new RotateTransform(-6), Margin = new Thickness(-30, 12, 0, 0) };
        var import = Ui.Button("Import a video", ImportVideoAsync);
        var text = Ui.Text("Press Start recording when you’re ready, or bring in a video you already have.", 13, color: Ui.Dim);
        text.TextAlignment = TextAlignment.Center; text.MaxWidth = 340;
        var head = new TextBlock { Text = "No recordings yet", FontSize = 18, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center };
        import.HorizontalAlignment = HorizontalAlignment.Center;
        return new StackPanel { Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 80),
            Children = { new Panel { Height = 96, Children = { back, tile } }, head, text, import } };
    }

    private async Task LoadPictureAsync(RecordingProject p, Image image)
    {
        try
        {
            var file = Path.Combine(_main.Store.FolderOf(p.Id), "cover.jpg");
            if (!File.Exists(file)) await Task.Run(() => MediaAnalysis.WriteCoverAsync(p, _main.Store.MediaPath(p)!, file));
            image.Source = await Task.Run(() => { using var s = File.OpenRead(file); return Bitmap.DecodeToWidth(s, 520); });
        }
        catch (Exception e) when (e is MediaException or IOException or InvalidOperationException or ArgumentException) { } // a card without a picture still works
    }

    private async Task<string?> PickAsync(string title, string name, params string[] patterns)
    {
        var files = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(new() { Title = title, FileTypeFilter = [new(name) { Patterns = patterns }] });
        return files.Count == 0 ? null : files[0].TryGetLocalPath() ?? throw new IOException("That file is not on this computer. Copy it here first.");
    }
    private async Task ImportVideoAsync()
    {
        if (await PickAsync("Import a video", "Video", "*.mp4", "*.webm", "*.mkv", "*.mov") is { } path) await ImportAsync(path);
    }
    public async Task ImportAsync(string path)
    {
        var p = new RecordingProject { Title = Path.GetFileNameWithoutExtension(path), ScreenRecording = "screen" + Path.GetExtension(path).ToLowerInvariant() };
        p = await Recorder.DescribeRecordingAsync(p, path); // refuse unusable files before copying them
        _main.Toast("Copying the video…");
        try
        {
            Directory.CreateDirectory(_main.Store.FolderOf(p.Id));
            await Task.Run(() => File.Copy(path, _main.Store.MediaPath(p)!));
            await _main.Store.SaveAsync(p);
        }
        catch { _main.Store.Delete(p.Id); throw; }
        await _main.OpenProjectAsync(p);
    }
    private async Task OpenPackageAsync()
    {
        if (await PickAsync("Open a Showflow project", "Showflow project", "*.showflow") is not { } path) return;
        _main.Toast("Opening…");
        await _main.OpenProjectAsync(await _main.Store.ImportPackageAsync(path));
    }
}

/// <summary>A command for a key binding.</summary>
internal sealed class Command(Action run) : System.Windows.Input.ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => run();
}

/// <summary>
/// A row in the record panel that shows a choice and opens a menu to change it: an icon, a small caption, the
/// current value and a chevron (device rows), or caption on the left and value on the right (option rows).
/// </summary>
internal sealed class RowPicker<T> : UserControl where T : notnull
{
    private readonly Func<T, string> _name;
    private readonly Button _button = new() { Classes = { "row" } };
    private readonly TextBlock _caption = new() { FontSize = 12 }, _value = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly ContentControl _icon = new() { Width = 18, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
    private IReadOnlyList<T> _items = [];
    private T? _selected;
    public event Action<T>? Changed;

    public RowPicker(string? icon, string caption, Func<T, string> name)
    {
        _name = name; Icon = icon; Caption = caption;
        _caption.Foreground = AppTheme.Text3;
        var chevron = Ui.Icon(Icons.Down, 14, AppTheme.Text3); chevron.Margin = new Thickness(8, 0, 0, 0);
        var grid = new DockPanel { Children = { _icon, chevron, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1, Children = { _caption, _value } } } };
        DockPanel.SetDock(_icon, Dock.Left); DockPanel.SetDock(chevron, Dock.Right);
        _button.Content = grid;
        _button.Flyout = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        _button.Click += (_, _) => Fill();
        Content = _button;
        Show();
    }

    public string? Icon { set { _icon.Content = value is null ? null : Ui.Icon(value, 18, AppTheme.Text2); _icon.IsVisible = value is not null; } }
    public string Caption { set { _caption.Text = value; Avalonia.Automation.AutomationProperties.SetName(_button, value); } }
    public string Empty { get; set; } = "None";
    public bool Tall { set => _button.Classes.Set("tall", value); }
    /// <summary>Caption on the left, value on the right, for short option rows.</summary>
    public bool Inline
    {
        set
        {
            if (!value) return;
            var chevron = Ui.Icon(Icons.Down, 14, AppTheme.Text3); chevron.Margin = new Thickness(8, 0, 0, 0);
            _caption.FontSize = 14; _caption.Foreground = AppTheme.Text2; _caption.VerticalAlignment = VerticalAlignment.Center;
            _value.FontWeight = FontWeight.SemiBold; _value.VerticalAlignment = VerticalAlignment.Center;
            ((Panel)_caption.Parent!).Children.Remove(_caption); ((Panel)_value.Parent!).Children.Remove(_value);
            var d = new DockPanel { Children = { chevron, _value, _caption } };
            DockPanel.SetDock(chevron, Dock.Right); DockPanel.SetDock(_value, Dock.Right);
            _button.Content = d;
        }
    }
    public bool Dimmed { set => _value.Opacity = _caption.Opacity = value ? 0.45 : 1; }

    public IReadOnlyList<T> Items { get => _items; set { _items = value; Show(); } }
    public T? Selected { get => _selected; set { _selected = value; Show(); } }

    private void Show()
    {
        _value.Text = _selected is null ? Empty : _name(_selected);
        _button.IsEnabled = _items.Count > 0;
        ToolTip.SetTip(_button, _value.Text);
    }

    private void Fill()
    {
        var f = (MenuFlyout)_button.Flyout!;
        f.Items.Clear();
        foreach (var item in _items)
        {
            var it = item;
            var m = new MenuItem { Header = _name(item), Icon = Equals(item, _selected) ? Ui.Icon(Icons.Check, 16) : null };
            m.Click += (_, _) => { _selected = it; Show(); Changed?.Invoke(it); };
            f.Items.Add(m);
        }
    }
}
