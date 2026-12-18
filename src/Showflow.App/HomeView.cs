using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Showflow.Core;
using Showflow.Media;
using Showflow.Media.Capture;
using Showflow.Storage;

namespace Showflow.App;

/// <summary>One thing to do (record), and everything recorded so far.</summary>
internal sealed class HomeView : UserControl
{
    private static readonly AudioDevice NoMic = new("", "No microphone", false, false), NoSound = new("", "No computer sound", false, true);
    private readonly MainWindow _main;
    private readonly ComboBox _source = new(), _mic = new(), _system = new();
    private readonly TextBlock _status = Ui.Text("", 14, color: Ui.Dim), _empty = Ui.Text("Your recordings will appear here. Press the round button to make the first one, or import a video you already have.", 14, color: Ui.Dim);
    private readonly WrapPanel _cards = new() { ItemSpacing = 18, LineSpacing = 18 };
    private readonly Button _record;
    private bool _starting;

    public HomeView(MainWindow main)
    {
        _main = main;
        var settings = AppSettings.Current;

        var speech = new SpeechPanel();
        var speechButton = new Button { Content = Ui.IconText(Icons.Speech, speech.Summary, down: true), Flyout = new Flyout { Content = speech, Placement = PlacementMode.BottomEdgeAlignedRight } }.Quiet();
        ToolTip.SetTip(speechButton, "Download, choose and delete speech models");
        speech.Changed += () => speechButton.Content = Ui.IconText(Icons.Speech, speech.Summary, down: true);
        var assistant = new AssistantPanel();
        var assistantButton = new Button { Content = Ui.IconText(Icons.Bot, AssistantPanel.Summary, down: true), Flyout = new Flyout { Content = assistant, Placement = PlacementMode.BottomEdgeAlignedRight } }.Quiet();
        ToolTip.SetTip(assistantButton, "Optional AI helper for titles, chapters and summaries, using your own Ollama");
        assistant.Changed += () => assistantButton.Content = Ui.IconText(Icons.Bot, AssistantPanel.Summary, down: true);
        var name = Ui.Text("Showflow", 20, true);
        var header = new DockPanel { Margin = new Thickness(28, 18, 20, 0) };
        var tools = Ui.Row(assistantButton, speechButton); tools.Spacing = 4;
        DockPanel.SetDock(tools, Dock.Right);
        header.Children.Add(tools); header.Children.Add(name);

        _record = new Button { Classes = { "record" }, Content = new Avalonia.Controls.Shapes.Ellipse { Width = 36, Height = 36, Fill = Ui.OnAccent } };
        Avalonia.Automation.AutomationProperties.SetName(_record, "Start recording");
        _record.Click += async (_, _) => await Ui.Guard(_record, StartAsync);
        var title = Ui.Text("Start recording", 22, true); title.TextAlignment = TextAlignment.Center;
        _status.TextAlignment = TextAlignment.Center; _status.Text = Hint;

        var fps = Ui.Choice(new[] { 30, 60, 15 }, settings.FrameRate, v => AppSettings.Change(s => s with { FrameRate = v }));
        var options = new Button
        {
            Content = Ui.Icon(Icons.Settings, 19), Flyout = new Flyout
            {
                Placement = PlacementMode.Bottom, Content = Dialogs.Spaced(Ui.Labeled("Frames per second", fps),
                    Ui.Check("Show the mouse pointer", !settings.HidePointer, v => AppSettings.Change(s => s with { HidePointer = !v })),
                    Ui.Check("Higher quality (bigger files)", settings.HighQuality, v => AppSettings.Change(s => s with { HighQuality = v })))
            }
        };
        options.Classes.Add("icon"); ToolTip.SetTip(options, "More recording options"); Avalonia.Automation.AutomationProperties.SetName(options, "More recording options");
        var pickers = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, ItemSpacing = 10, LineSpacing = 10 };
        foreach (var (icon, box, tip) in new[] { (Icons.Monitor, _source, "What to record"), (Icons.Mic, _mic, "Microphone"), (Icons.Speaker, _system, "Computer sound") }) pickers.Children.Add(Picker(icon, box, tip));
        pickers.Children.Add(options);

        var middle = new StackPanel { Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(40, 34, 40, 30) };
        _record.HorizontalAlignment = HorizontalAlignment.Center; _record.Margin = new Thickness(0, 0, 0, 6);
        pickers.Margin = new Thickness(0, 16, 0, 0);
        middle.Children.AddRange([_record, title, _status, pickers]);
        var stage = new Panel { Children = { new Border { Background = Ui.Stage, CornerRadius = new CornerRadius(14) }, new Viewfinder { Margin = new Thickness(18) }, middle } };

        var listTop = new DockPanel { Margin = new Thickness(0, 30, 0, 14) };
        var import = Ui.Menu(new Button { Content = Ui.IconText(Icons.Import, "Open", down: true) }.Quiet(), Ui.Item(Icons.Video, "Import a video…", ImportVideoAsync), Ui.Item(Icons.Package, "Open a .showflow project…", OpenPackageAsync));
        DockPanel.SetDock(import, Dock.Right);
        listTop.Children.Add(import); listTop.Children.Add(Ui.Text("Recordings", 18, true));

        var page = new StackPanel { MaxWidth = 1052, Margin = new Thickness(28, 16, 28, 40), Children = { stage, listTop, _empty, _cards } };
        var all = new DockPanel(); DockPanel.SetDock(header, Dock.Top);
        all.Children.Add(header); all.Children.Add(new ScrollViewer { Content = page });
        Content = all;

        AttachedToVisualTree += async (_, _) => await RefreshDevicesAsync();
        // A microphone plugged in meanwhile is simply there when the window is used again.
        main.Activated += async (_, _) => { if (IsEffectivelyVisible && !_starting) await RefreshDevicesAsync(); };
    }

    private static string Hint => CaptureSources.IsWayland ? "Your desktop will ask what to share." : "Everything stays on this computer.";

    private static Control Picker(string icon, ComboBox box, string tip)
    {
        box.Width = 250; box.Padding = new Thickness(40, 8, 8, 8); box.MinHeight = 38; ToolTip.SetTip(box, tip);
        Avalonia.Automation.AutomationProperties.SetName(box, tip);
        box.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<object>((o, _) => new TextBlock { Text = o?.ToString(), TextTrimming = TextTrimming.CharacterEllipsis });
        var i = Ui.Icon(icon, 18, Ui.Dim); i.HorizontalAlignment = HorizontalAlignment.Left; i.Margin = new Thickness(13, 0, 0, 0); i.IsHitTestVisible = false;
        return new Panel { Children = { box, i } };
    }

    private async Task RefreshDevicesAsync()
    {
        static void Fill<T>(ComboBox box, IReadOnlyList<T> items, Func<T, bool> keep, T fallback) where T : notnull
        {
            if (box.IsDropDownOpen || box.ItemsSource is IEnumerable<T> old && old.SequenceEqual(items)) return;
            var before = box.SelectedItem; box.ItemsSource = items;
            box.SelectedItem = before is T b && items.Contains(b) ? b : items.Where(keep).Cast<object?>().FirstOrDefault() ?? fallback;
        }
        var s = AppSettings.Current;
        var sources = await Task.Run(CaptureSources.List);
        if (sources.Count > 0) Fill(_source, sources, _ => false, sources[0]);
        IReadOnlyList<AudioDevice> audio = [];
        try { audio = await CaptureSources.ListAudioAsync(); } catch (Exception e) { _status.Text = "Sound devices could not be listed: " + e.Message; }
        var mics = audio.Where(a => !a.IsSystemAudio).Append(NoMic).ToList();
        Fill(_mic, mics, a => a.Id == s.Microphone, mics.FirstOrDefault(a => a.IsDefault) ?? mics[0]);
        Fill(_system, audio.Where(a => a.IsSystemAudio).Prepend(NoSound).ToList(), a => a.Id == s.SystemAudio, NoSound);
        _record.IsEnabled = sources.Count > 0;
        if (sources.Count == 0) _status.Text = "No screen was found to record. You can still import a video.";
    }

    private async Task StartAsync()
    {
        if (_source.SelectedItem is not CaptureSource source) throw new InvalidOperationException("Choose what to record first.");
        var mic = _mic.SelectedItem as AudioDevice ?? NoMic; var system = _system.SelectedItem as AudioDevice ?? NoSound;
        AppSettings.Change(x => x with { Microphone = mic.Id, SystemAudio = system.Id });
        var s = AppSettings.Current;
        _starting = true; Trace.Mark("record pressed");
        _status.Text = source.ChosenByDesktop ? "Choose what to share in your desktop’s window." : "Starting…";
        try
        {
            await _main.RecordAsync(new RecordingOptions(source)
            {
                Microphone = mic.Id.Length > 0 ? mic : null, SystemAudio = system.Id.Length > 0 ? system : null,
                FrameRate = s.FrameRate, HighQuality = s.HighQuality, ShowCursor = !s.HidePointer
            });
        }
        finally { _starting = false; _status.Text = Hint; }
    }

    public async Task RefreshAsync()
    {
        var projects = await _main.Store.ListAsync();
        _cards.Children.Clear();
        _empty.IsVisible = projects.Count == 0;
        foreach (var p in projects) _cards.Children.Add(Card(p));
    }

    private static string When(DateTimeOffset t)
    {
        var d = t.LocalDateTime; var days = (DateTime.Today - d.Date).Days;
        return days switch { 0 => $"Today, {d:t}", 1 => $"Yesterday, {d:t}", < 7 and > 0 => $"{d:dddd}", _ => $"{d:d MMM yyyy}" };
    }

    private Control Card(RecordingProject p)
    {
        const double w = 246; var ready = p.State == ProjectState.Ready;
        var image = new Image { Stretch = Stretch.UniformToFill };
        var picture = new Border { Height = w * 9 / 16, CornerRadius = new CornerRadius(8), ClipToBounds = true, Background = Ui.Stage, Child = image };
        var length = new Border { Background = new SolidColorBrush(Colors.Black, 0.72), CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 2), Margin = new Thickness(7), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Child = new TextBlock { Text = (Timeline.OutputDuration(p) is var d && d.TotalHours >= 1 ? d.ToString(@"h\:mm\:ss") : d.ToString(@"m\:ss")), FontSize = 12, Foreground = Brushes.White }, IsVisible = p.Duration > TimeSpan.Zero };
        var title = new TextBlock { Text = p.Title, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        var about = new TextBlock { Text = ready ? (p.Client is { Length: > 0 } c ? $"{When(p.CreatedAt)}, {c}" : When(p.CreatedAt)) : "Could not be recovered", FontSize = 13, Foreground = Ui.Dim, TextTrimming = TextTrimming.CharacterEllipsis };
        var more = new Button { Content = Ui.Icon(Icons.More, 18) }.Quiet(); more.Classes.Add("small"); Avalonia.Automation.AutomationProperties.SetName(more, "More for " + p.Title);
        Ui.Menu(more, Ui.Item(Icons.Copy, "Duplicate", async () => { await _main.Store.DuplicateAsync(p); await RefreshAsync(); }), Ui.Item(Icons.Trash, "Delete…", async () =>
        {
            if (!await Dialogs.Confirm(this, "Delete this recording?", $"“{p.Title}” and its video will be permanently deleted.", "Delete")) return;
            _main.Store.Delete(p.Id); await RefreshAsync(); _main.Toast("Recording deleted");
        }));
        DockPanel.SetDock(more, Dock.Right);
        var text = new DockPanel { Margin = new Thickness(2, 8, 0, 2), Children = { more, new StackPanel { Spacing = 2, Children = { title, about } } } };
        var card = new Button { Classes = { "card" }, Width = w + 16, Content = new StackPanel { Margin = new Thickness(8), Children = { new Panel { Children = { picture, length } }, text } } };
        card.Click += async (_, _) => { if (ready) await Ui.Guard(card, () => _main.OpenProjectAsync(p)); };
        if (ready) _ = LoadPictureAsync(p, image);
        return card;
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

/// <summary>Corner marks like those in a camera's viewfinder.</summary>
internal sealed class Viewfinder : Control
{
    public Viewfinder() => IsHitTestVisible = false;
    public override void Render(DrawingContext c)
    {
        var pen = new Pen(new SolidColorBrush(Color.Parse("#F3F2EF"), 0.3), 2, lineCap: PenLineCap.Round); const double n = 26;
        double w = Bounds.Width, h = Bounds.Height;
        foreach (var (x, y, dx, dy) in new[] { (1d, 1d, 1, 1), (w - 1, 1d, -1, 1), (1d, h - 1, 1, -1), (w - 1, h - 1, -1, -1) })
        {
            c.DrawLine(pen, new(x, y), new(x + n * dx, y)); c.DrawLine(pen, new(x, y), new(x, y + n * dy));
        }
    }
}
