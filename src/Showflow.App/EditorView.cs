using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Showflow.Core;
using Showflow.Media;
using Showflow.Media.Capture;
using Showflow.Media.Playback;
using Showflow.Storage;

namespace Showflow.App;

internal sealed class EditorView : UserControl
{
    /// <summary>The rail on the left. Variations (circle, blur) are chosen afterwards, so that drawing always takes one click.</summary>
    private static readonly (string Tool, string Label, string Icon, string Tip)[] Rail =
    [
        ("Box", "Box", Icons.Box, "Draw a box or circle (1)"), ("Arrow", "Arrow", Icons.Arrow, "Point at something (2)"), ("Text", "Text", Icons.Text, "Add a label (3)"),
        ("Step", "Step", Icons.Step, "Number the steps (4)"), ("Spotlight", "Spotlight", Icons.Spotlight, "Darken everything else (5)"), ("Mask", "Hide", Icons.Hide, "Cover or blur something private (6)"), ("Zoom", "Zoom", Icons.Zoom, "Zoom in on a part (7)")
    ];
    private static readonly string[] Colors = AppTheme.Markup;
    private readonly MainWindow _main;
    private readonly EditHistory _edit;
    private readonly string _file;
    private readonly IReadOnlyList<CursorSample>? _cursor;
    private readonly PreviewPlayer _player;
    private readonly VideoView _video;
    private readonly TimelineView _timeline;
    private readonly Dictionary<string, Button> _toolButtons = [];
    private readonly StackPanel _inspector = new() { Spacing = 12, Margin = new Thickness(2, 0, 12, 0) };
    private readonly ScrollViewer _inspectorScroll;
    private readonly TranscriptView _transcript;
    private readonly ContentControl _side = new();
    private readonly Button _details, _words, _findTab;
    private readonly FindView _find;
    private readonly TextBlock _time = Ui.Text("", 14, true), _length = Ui.Text("", 13, color: Ui.Dim), _saved = Ui.Text("", 13, color: Ui.Dim), _tip = Ui.Text("", 14, color: Ui.Dim);
    private readonly Button _play, _undo, _redo;
    private readonly DispatcherTimer _autosave;
    private readonly CancellationTokenSource _closed = new();
    private readonly Dictionary<int, float[]> _waves = [];
    private PreviewFrame? _latest;
    private int _frameQueued;
    private bool _unsaved, _fromInspector;
    private Task _saving = Task.CompletedTask;
    private string _color = Colors[0];

    public EditorView(MainWindow main, RecordingProject p)
    {
        _main = main; Focusable = true;
        _edit = new EditHistory(p);
        _file = main.Store.MediaPath(p)!;
        _cursor = LoadCursor(p);
        _player = new PreviewPlayer(p, _file);
        _video = new VideoView(_edit, _cursor) { Pointers = PointerArt.Load(main.Store.FolderOf(p.Id)) };
        _timeline = new TimelineView(_edit);
        _play = new Button { Classes = { "play" } }; ToolTip.SetTip(_play, "Play or pause (Space)"); _play.Click += (_, _) => _ = TogglePlay(); ShowPlaying(false);
        _undo = Ui.IconButton(Icons.Undo, "Undo (Ctrl+Z)", _edit.Undo); _redo = Ui.IconButton(Icons.Redo, "Redo (Ctrl+Y)", _edit.Redo);
        _inspectorScroll = new ScrollViewer { Content = _inspector };
        _transcript = new TranscriptView(_edit);
        _details = Ui.Button("Details", () => ShowSide(false)); _words = Ui.Button("Transcript", () => ShowSide(true), "Read, correct and cut the video by its words");
        _find = new FindView(_edit, _file);
        _findTab = Ui.Button("Find", ShowFind, "Find words said or shown on screen (Ctrl+F)");
        _details.Classes.Add("tab"); _words.Classes.Add("tab"); _findTab.Classes.Add("tab");
        _find.Go += t => _ = SeekAsync(t);
        _find.ReadScreenRequested += () => Ui.Guard(_find, ReadScreenAsync);
        _transcript.Go += t => _ = SeekAsync(t);
        _transcript.Cut += ToastUndo;
        _transcript.TranscribeRequested += () => _ = Ui.Guard(_transcript, TranscribeAsync);
        _transcript.AssistRequested += () => _ = Ui.Guard(_transcript, WriteWithAssistantAsync);
        _transcript.RetakeRequested += id => _ = Ui.Guard(_transcript, () => RetakeAsync(id));
        Content = Build(p);
        ShowSide(Captions.Of(p).Any());

        _player.FrameReady += f =>
        {
            _latest = f; // if the screen is slower than the video, only the newest frame is drawn
            if (Interlocked.Exchange(ref _frameQueued, 1) == 0) Dispatcher.UIThread.Post(ShowFrame, DispatcherPriority.Render);
        };
        _player.StateChanged += () => Dispatcher.UIThread.Post(() =>
        {
            _video.Playing = _player.IsPlaying; ShowPlaying(_player.IsPlaying);
            if (!_player.IsPlaying) { UpdateTime(); _video.Compose(); if (!_player.HasSound && !_toldSilent) { _toldSilent = true; Toast("No sound device was found, so playback is silent."); } }
        });
        _player.Failed += m => Dispatcher.UIThread.Post(() => Toast("Playback problem: " + m));
        _video.SelectionRequested += id => Select(id, null);
        _video.Drawn += OnDrawn;
        _timeline.SelectionRequested += Select;
        _timeline.Seek += t => _ = SeekAsync(t);
        _autosave = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _autosave.Tick += (_, _) => { _autosave.Stop(); _ = SaveAsync(); };
        _edit.Changed += OnEdited;
        AddHandler(KeyDownEvent, OnKey, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        RefreshButtons(); ShowInspector();
        _player.ShowCurrent();
        _ = AnalyseAsync();
        _ = PrepareScrubbingAsync();
        ShowTip();
    }

    private bool _toldSilent;
    private void Toast(string text, string? action = null, Action? act = null) => _main.Toast(text, action, act);
    private void ToastUndo(string text) => Toast(text, "Undo", _edit.Undo);
    private void ShowPlaying(bool playing) => _play.Content = Ui.Icon(playing ? Icons.Pause : Icons.Play, 17, Ui.OnAccent, solid: true);
    private async Task PrepareScrubbingAsync()
    {
        try { _player.UseScrubCache(await ScrubCache.OpenAsync(_file, _closed.Token)); }
        catch (Exception e) when (e is MediaException or IOException or OperationCanceledException or UnauthorizedAccessException) { } // scrubbing still works, only slower
    }
    /// <summary>One line under the picture that says what to do with the tool in hand.</summary>
    private void ShowTip() => _tip.Text = _video.Tool switch
    {
        "Zoom" => "Drag around the part to zoom in on.",
        "Arrow" => "Drag from where the arrow starts to what it points at.",
        "Step" => "Click where the number should go.",
        "Text" => "Click where the label should go, or drag to choose its size.",
        "Mask" or "Blur" or "Pixelate" => "Drag over what nobody should see.",
        { } => "Drag on the picture to draw it.",
        _ => AppSettings.Current.SeenEditorTip ? "" : "Pick a tool on the left to point something out, or press Polish to tidy the whole video."
    };

    private readonly Button _clientChip = new() { Classes = { "chip" }, Height = 26, FontSize = 12 };
    private readonly Button _captionsToggle = new() { Classes = { "ghost", "icon" } };
    private readonly Button _rate = new() { Classes = { "ghost", "small" }, Content = "1×" };

    /// <summary>The editor from the design: top bar, tool rail, picture, timeline, and the side panel on the right.</summary>
    private Control Build(RecordingProject p)
    {
        var title = Ui.Field(p.Title, t => { if (string.IsNullOrWhiteSpace(t)) return false; _edit.Apply(_edit.Current with { Title = t.Trim() }); return true; });
        title.Classes.Add("title"); ToolTip.SetTip(title, "Rename");
        _time.FontFeatures = Ui.Digits; _length.FontFeatures = Ui.Digits; _time.TextWrapping = _length.TextWrapping = TextWrapping.NoWrap;

        // ---- Top bar, 52 high ----
        var polish = Ui.Button("Polish", PolishAsync, "Tidy the whole video in one go: pauses, sound, zooms, captions").With(Icons.Polish);
        var export = Ui.Menu(new Button { Content = Ui.IconText(Icons.Share, "Export") }.Primary(), Ui.Item(Icons.Video, "Video…", ExportAsync, "Ctrl+E"), Ui.Item(Icons.Guide, "Step-by-step guide…", GuideAsync),
            Ui.Item(Icons.Picture, "This picture…", ScreenshotAsync), new Separator(), Ui.Item(Icons.Package, "Project file, to move or keep…", PackageAsync));
        ((MenuFlyout)export.Flyout!).Placement = PlacementMode.BottomEdgeAlignedRight;
        _clientChip.Flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedLeft, Content = new ClientPicker(_main.Store, () => _edit.Current.Client, SetClient) };
        ToolTip.SetTip(_clientChip, "Client");
        ShowClient();
        var saved = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0), Children = { Ui.Icon(Icons.Check, 13, Ui.Faint), _saved } };
        _saved.Foreground = Ui.Faint; _saved.FontSize = 12; _saved.Text = "Saved";
        var back = Ui.IconButton(Icons.Back, "Back to your recordings", _main.GoHomeAsync, 18);
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Children = { back, title, _clientChip, saved } };
        var gap = new Border { Width = 1, Height = 22, Background = AppTheme.Border, Margin = new Thickness(4, 0) };
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Children = { _undo, _redo, gap, _exportPill, polish, export } };
        var top = new Border
        {
            Height = 52, BorderBrush = AppTheme.Border, BorderThickness = new Thickness(0, 0, 0, 1), Background = Brushes.Transparent,
            Padding = new Thickness(10, 0, MainWindow.OwnTitleBar ? 150 : 12, 0), Child = new DockPanel { Children = { right, left } }
        };
        DockPanel.SetDock(right, Dock.Right);

        // ---- Tool rail, 64 wide ----
        var rail = new StackPanel { Spacing = 4, Margin = new Thickness(0, 10, 0, 10) };
        foreach (var t in Rail) rail.Children.Add(RailButton(t.Tool, t.Label, t.Icon, t.Tip));
        var railBox = new Border { Width = 64, BorderBrush = AppTheme.Border, BorderThickness = new Thickness(0, 0, 1, 0),
            Child = new Viewbox { Child = rail, StretchDirection = StretchDirection.DownOnly, VerticalAlignment = VerticalAlignment.Top } };

        // ---- The picture and its controls ----
        var stage = new Border { Background = AppTheme.Sunken, ClipToBounds = true, Child = _video, Padding = new Thickness(16) };
        _time.FontSize = 14; _time.FontWeight = FontWeight.SemiBold; _length.FontSize = 13;
        var clock = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Children = { _time, _length } };
        _rate.Flyout = RateMenu(); ToolTip.SetTip(_rate, "Playback speed here. The finished video isn’t affected.");
        _captionsToggle.Content = Ui.Icon(Icons.Captions, 18); ToolTip.SetTip(_captionsToggle, "Show captions in the video");
        _captionsToggle.Click += (_, _) => _edit.Apply(_edit.Current with { BurnCaptions = !_edit.Current.BurnCaptions });
        _tip.FontSize = 12; _tip.Foreground = Ui.Faint; _tip.HorizontalAlignment = HorizontalAlignment.Center; _tip.TextWrapping = TextWrapping.NoWrap; _tip.TextTrimming = TextTrimming.CharacterEllipsis;
        var controlsRight = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Children = { _rate, _captionsToggle } };
        var controlsLeft = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Center, Children = { _play, clock } };
        var controls = new DockPanel { Height = 56, Margin = new Thickness(16, 0, 12, 0), Children = { controlsLeft, controlsRight, _tip } };
        DockPanel.SetDock(controlsLeft, Dock.Left); DockPanel.SetDock(controlsRight, Dock.Right); _tip.Margin = new Thickness(16, 0);
        var picture = new DockPanel { Children = { controls, stage } }; DockPanel.SetDock(controls, Dock.Bottom);

        // ---- Timeline toolbar and timeline ----
        var split = Ui.Button("Split", Split, "Split at the playhead  S").With(Icons.Split); split.Classes.Add("ghost"); split.Classes.Add("small");
        var cut = Ui.Menu(new Button { Classes = { "ghost", "small" }, Content = Ui.IconText(Icons.Cut, "Cut") },
            Ui.Item(Icons.Cut, "Everything before here", () => _edit.Apply(Timeline.TrimStart(_edit.Current, _player.Position)), "I"),
            Ui.Item(Icons.Cut, "Everything after here", () => _edit.Apply(Timeline.TrimEnd(_edit.Current, _player.Position)), "O"),
            Ui.Item(Icons.Speech, "Long pauses", CutSilences));
        var marker = Ui.Button("Marker", AddMarker, "Mark this moment as a chapter and a step in the guide  M").With(Icons.Marker); marker.Classes.Add("ghost"); marker.Classes.Add("small");
        var add = Ui.Menu(new Button { Classes = { "ghost", "small" }, Content = Ui.IconText(Icons.Plus, "Add") }, Ui.Item(Icons.Captions, "Transcript and captions…", TranscribeAsync), Ui.Item(Icons.Zoom, "Zooms on my mouse clicks", SuggestZooms));
        var zoomOut = Ui.IconButton(Icons.Minus, "Show more of the timeline", () => _timeline.Zoom(1 / 1.6), 15); zoomOut.Classes.Add("small");
        var zoomIn = Ui.IconButton(Icons.Plus, "Show more detail  Ctrl+wheel", () => _timeline.Zoom(1.6), 15); zoomIn.Classes.Add("small");
        var fit = Ui.Button("Fit", () => _timeline.Zoom(0), "Show the whole video"); fit.Classes.Add("ghost"); fit.Classes.Add("small");
        var scale = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { zoomOut, zoomIn, fit } };
        var bar = new DockPanel { Height = 40, Margin = new Thickness(8, 0, 10, 0), Children = { scale, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { split, cut, marker, add } } } };
        DockPanel.SetDock(scale, Dock.Right); scale.VerticalAlignment = VerticalAlignment.Center;
        var timeline = new DockPanel { Children = { bar, new ScrollViewer { Content = _timeline } } };
        DockPanel.SetDock(bar, Dock.Top);
        var lower = new Border { BorderBrush = AppTheme.Border, BorderThickness = new Thickness(0, 1, 0, 0), Child = timeline };

        // The rail and picture over the timeline; the side panel runs the full height on the right.
        var work = new Grid { RowDefinitions = new("*,Auto,280"), ColumnDefinitions = new("Auto,*") };
        var splitter = new GridSplitter { Height = 5, Background = Brushes.Transparent, ResizeDirection = GridResizeDirection.Rows };
        work.RowDefinitions[0].MinHeight = 260; work.RowDefinitions[2].MinHeight = 150;
        Grid.SetRow(railBox, 0); Grid.SetRow(picture, 0); Grid.SetColumn(picture, 1);
        Grid.SetRow(splitter, 1); Grid.SetColumnSpan(splitter, 2); Grid.SetRow(lower, 2); Grid.SetColumnSpan(lower, 2);
        work.Children.AddRange([railBox, picture, splitter, lower]);
        var side = new Border { Width = 340, BorderBrush = AppTheme.Border, BorderThickness = new Thickness(1, 0, 0, 0), Padding = new Thickness(14, 14, 14, 10), Child = SidePanel() };
        var body = new DockPanel { Children = { side, work } }; DockPanel.SetDock(side, Dock.Right);
        var all = new DockPanel { Children = { top, body } }; DockPanel.SetDock(top, Dock.Top);
        return all;
    }

    private MenuFlyout RateMenu()
    {
        var f = new MenuFlyout { Placement = PlacementMode.TopEdgeAlignedRight };
        foreach (var r in new[] { 0.5, 1, 1.5, 2 })
            f.Items.Add(Ui.Item(Icons.Play, $"{r:0.#}×", async () => { await _player.SetRateAsync(r); _rate.Content = $"{r:0.#}×"; }));
        return f;
    }

    private void ShowClient()
    {
        var c = _edit.Current.Client;
        _clientChip.Content = string.IsNullOrWhiteSpace(c) ? "Add client" : c;
        _clientChip.Classes.Set("ghost", string.IsNullOrWhiteSpace(c));
    }
    private void SetClient(string? client)
    {
        _fromInspector = true;
        try { _edit.Apply(_edit.Current with { Client = string.IsNullOrWhiteSpace(client) ? null : client.Trim() }); } finally { _fromInspector = false; }
        ShowClient();
        _clientChip.Flyout?.Hide();
        ShowInspector();
    }

    private Button RailButton(string tool, string label, string icon, string tip)
    {
        var b = new Button { Classes = { "tool" }, Content = new StackPanel { Spacing = 3, Children =
        {
            new Panel { HorizontalAlignment = HorizontalAlignment.Center, Children = { Ui.Icon(icon, 20) } }, new TextBlock { Text = label, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center }
        } } };
        b.Click += (_, _) => ChooseTool(_video.Tool == tool ? null : tool);
        ToolTip.SetTip(b, tip); ToolTip.SetPlacement(b, PlacementMode.Right);
        Avalonia.Automation.AutomationProperties.SetName(b, tip);
        _toolButtons[tool] = b;
        return b;
    }

    private Control SidePanel()
    {
        var tabs = new Grid { ColumnDefinitions = new("*,*,*"), ColumnSpacing = 2, Children = { _details, _words, _findTab } };
        Grid.SetColumn(_words, 1); Grid.SetColumn(_findTab, 2);
        _details.HorizontalAlignment = _words.HorizontalAlignment = _findTab.HorizontalAlignment = HorizontalAlignment.Stretch;
        var track = new Border { Classes = { "track" }, Child = tabs, Margin = new Thickness(0, 0, 0, 14) };
        DockPanel.SetDock(track, Dock.Top);
        return new DockPanel { Children = { track, _side } };
    }
    /// <summary>Hides the camera (or shows it large) for five seconds from the playhead; the stretch can be moved and resized on the timeline.</summary>
    private void AddCameraStretch(bool hidden)
    {
        var at = _player.Position;
        var length = TimeSpan.FromSeconds(Math.Min(5, Math.Max(0.5, (_edit.Current.Duration - at).TotalSeconds)));
        var stretch = new CameraEvent { Start = at, Duration = length, Hidden = hidden };
        _edit.Apply(_edit.Current with { Events = [.. _edit.Current.Events, stretch] });
        Select(stretch.Id, null);
    }

    private void ShowFind()
    {
        _side.Content = _find;
        foreach (var (b, on) in new[] { (_details, false), (_words, false), (_findTab, true) }) b.Classes.Set("on", on);
        _find.Refresh();
        Dispatcher.UIThread.Post(_find.FocusSearch);
    }

    /// <summary>Reads everything on screen once, so the Find tab can search it too.</summary>
    private async Task ReadScreenAsync()
    {
        await _player.PauseAsync();
        var p = _edit.Current;
        List<ScreenLine>? lines = null;
        try
        {
            var fetched = !TextFinder.IsReady;
            if (fetched) await Dialogs.Progress(this, "Reading the screen", (progress, ct) => TextFinder.DownloadAsync(progress, ct), doing: $"Downloading the screen reader ({TextFinder.Megabytes} MB)", note: "first time only");
            await Dialogs.Progress(this, "Reading the screen", async (progress, ct) => lines = await ScreenIndex.BuildAsync(_file, p, progress, ct),
                done: fetched ? [$"Downloaded the screen reader ({TextFinder.Megabytes} MB, first time only)"] : null, length: p.Duration, note: "nothing is uploaded");
        }
        catch (OperationCanceledException) { return; }
        if (lines is not null) { _find.ScreenRead(lines); Toast($"Read {lines.Count} lines of text on screen."); }
    }

    private void ShowSide(bool transcript)
    {
        _side.Content = transcript ? _transcript : _inspectorScroll;
        foreach (var (b, on) in new[] { (_details, !transcript), (_words, transcript), (_findTab, false) }) b.Classes.Set("on", on);
        if (transcript) _transcript.Refresh();
    }

    /// <summary>The whole tidy-up in one step, each part optional, all of it undone by a single undo.</summary>
    private async Task PolishAsync()
    {
        await _player.PauseAsync();
        var p = _edit.Current; var voice = p.AudioTracks.FirstOrDefault(t => t.Kind == AudioKind.Microphone) ?? p.AudioTracks.FirstOrDefault();
        var clicks = p.Events.OfType<ClickEvent>().Any(); var model = SpeechPanel.Preferred(); var captioned = Captions.Of(p).Any();
        // As designed: each fix with what it does, and on the right what it will work on.
        CheckBox Offer(string text, string about, bool possible, bool on, string? detail = null)
        {
            var words = new StackPanel { Margin = new Thickness(4, 0, 0, 0), Children = { Ui.Text(text, 14, true), Ui.Text(about, 13, color: Ui.Dim) } };
            var row = new DockPanel { Children = { words } };
            if (detail is not null && possible)
            {
                var right = new TextBlock { Text = detail, FontSize = 12, Foreground = Ui.Faint, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(10, 2, 0, 0) };
                DockPanel.SetDock(right, Dock.Right); row.Children.Insert(0, right);
            }
            return new CheckBox { IsChecked = possible && on, IsEnabled = possible, Content = row, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        }
        var clickCount = p.Events.OfType<ClickEvent>().Count();
        var micName = voice is { } v0 ? (v0.Kind == AudioKind.Microphone ? "Mic" : "Sound") : null;
        var pauses = Offer("Cut long pauses", voice is null ? "This recording has no sound." : "Takes out silences longer than a second.", voice is not null, true, micName);
        var sound = Offer("Improve the sound", voice is null ? "This recording has no sound." : "Less background noise, steadier loudness.", voice is not null, true, micName);
        var zooms = Offer("Zoom in on clicks", clicks ? "Follows what you clicked on." : "No clicks were noted in this recording.", clicks, true, $"{clickCount} click{(clickCount == 1 ? "" : "s")}");
        var words = Offer("Write a transcript", voice is null ? "This recording has no sound." : captioned ? "Already done. Tick to do it again." : model.IsHere ? "For captions, guides and cutting by words." : $"Downloads a {model.Megabytes} MB speech model first, once.", voice is not null, !captioned, model.Name + " model");
        var ai = Offer("Name it, add chapters and a summary", voice is null ? "This recording has no sound." : AssistantPanel.Ready ? $"Written from the transcript by {AppSettings.Current.AssistantModel} on your Ollama." : "Turn on the AI helper on the main screen to use this.",
            voice is not null && AssistantPanel.Ready, p.Title == new RecordingProject().Title || !p.Events.OfType<MarkerEvent>().Any());
        var secrets = Offer("Cover private details", TextFinder.IsReady ? "Reads the screen for emails, phone and card numbers, and covers them. Takes a little while." : $"Downloads a {TextFinder.Megabytes} MB text model first, once. Reads the screen for emails, phone and card numbers, and covers them.", true, false, "Solid boxes");
        if (!await PolishChoices([pauses, sound, zooms, words, ai, secrets])) return;
        List<CaptionEvent>? found = null;
        if (words.IsChecked == true)
        {
            if (!model.IsHere) await Dialogs.Progress(this, "Getting the speech model", (progress, ct) => Transcriber.DownloadAsync(model, progress, ct));
            await Dialogs.Progress(this, "Writing the transcript", async (progress, ct) => found = await Transcriber.TranscribeAsync(_file, voice!.StreamIndex, model, AppSettings.Current.Language, new WordList(AppSettings.Current.Words, p.Client), progress, ct), length: p.Duration, doing: "Listening", note: "nothing is uploaded");
        }
        List<PrivateFind>? spotted = null;
        if (secrets.IsChecked == true)
        {
            try
            {
                var fetched = !TextFinder.IsReady;
                if (fetched) await Dialogs.Progress(this, "Looking for private details", (progress, ct) => TextFinder.DownloadAsync(progress, ct), doing: $"Downloading the screen reader ({TextFinder.Megabytes} MB)",
                    note: "then it checks the video once a second for emails, phone numbers and card numbers");
                await Dialogs.Progress(this, "Looking for private details", async (progress, ct) => spotted = await PrivateText.ScanAsync(_file, p, progress, ct),
                    done: fetched ? [$"Downloaded the screen reader ({TextFinder.Megabytes} MB, first time only)"] : null, length: p.Duration, doing: "Checking", note: "nothing is uploaded");
            }
            catch (OperationCanceledException) { }
            catch (MediaException e) { await Dialogs.Message(this, "Private details couldn’t be checked", e.Message); }
        }
        var q = _edit.Current; var done = new List<string>();
        if (spotted is not null)
        {
            var covers = PrivateText.Covers(q, spotted);
            if (covers.Count > 0)
            {
                q = q with { Events = [.. q.Events, .. covers] };
                done.Add("covered " + string.Join(", ", covers.GroupBy(c => c.Text).Select(g => $"{g.Count()} {g.Key!.ToLowerInvariant()}{(g.Count() == 1 ? "" : g.Key!.EndsWith('s') ? "es" : "s")}")));
            }
            else done.Add("found no private details");
        }
        if (found is { Count: > 0 }) { q = q with { Events = [.. q.Events.Where(e => e is not CaptionEvent), .. KeepRetakenWords(q, found)] }; done.Add("wrote the transcript"); }
        if (pauses.IsChecked == true && voice is not null)
        {
            if (!_waves.TryGetValue(voice.StreamIndex, out var peaks)) peaks = _waves[voice.StreamIndex] = await MediaAnalysis.WaveformAsync(_file, voice.StreamIndex, _closed.Token);
            var before = Timeline.OutputDuration(q);
            if (peaks.Length > 0 && peaks.Max() >= 0.02) foreach (var (from, to) in MediaAnalysis.Silences(peaks)) q = Timeline.RemoveRange(q, from, to);
            var saved = before - Timeline.OutputDuration(q);
            if (saved > TimeSpan.FromSeconds(0.5)) done.Add($"cut {saved.TotalSeconds:0} seconds of pauses");
        }
        if (sound.IsChecked == true && voice is not null) { q = q with { AudioTracks = q.AudioTracks.Select(t => t == voice ? t with { ReduceNoise = true, Normalize = true } : t).ToList() }; done.Add("improved the sound"); }
        if (zooms.IsChecked == true) { q = Camera.AddAutomaticZooms(q); if (q.Events.Any(e => e is ZoomEvent { Automatic: true })) done.Add("added zooms"); }
        string? aiProblem = null;
        if (ai.IsChecked == true && Captions.Of(q).Any())
        {
            try { if (await SuggestAsync(q, new Request()) is { } s) { var before = q; q = Assistant.Apply(q, s); done.Add(Wrote(before, q)); } }
            catch (MediaException e) { aiProblem = e.Message; }
        }
        if (aiProblem is not null && done.Count == 0) { Toast(aiProblem); return; }
        if (done.Count == 0) { Toast("Nothing needed tidying."); return; }
        _edit.Apply(q);
        if (found is { Count: > 0 }) ShowSide(true);
        var list = done.Count == 1 ? done[0] : string.Join(", ", done.SkipLast(1)) + " and " + done[^1];
        Toast(char.ToUpper(list[0]) + list[1..] + ".", "Undo all", _edit.Undo); // one undo takes back the whole Polish
        if (aiProblem is not null) await Dialogs.Message(this, "The AI helper didn't write anything", aiProblem);
    }

    /// <summary>Asks the user's own Ollama for suggestions, with a progress window. Null when cancelled.</summary>
    private async Task<Suggestions?> SuggestAsync(RecordingProject p, Request want)
    {
        if (AssistantPanel.Server is not { } server) throw new MediaException("Turn on the AI helper on the main screen first: it needs an Ollama server of yours.");
        Suggestions? result = null;
        try { await Dialogs.Progress(this, $"Writing with {AppSettings.Current.AssistantModel}", async (progress, ct) => result = await server.SuggestAsync(AppSettings.Current.AssistantModel!, p, want, progress, ct)); }
        catch (OperationCanceledException) { return null; }
        return result;
    }

    /// <summary>Says what actually changed, which can be less than was suggested.</summary>
    private static string Wrote(RecordingProject before, RecordingProject after)
    {
        var parts = new List<string>();
        if (after.Title != before.Title) parts.Add("named it");
        var chapters = after.Events.Count(e => e is MarkerEvent { Suggested: true });
        if (chapters > 0) parts.Add($"added {chapters} chapter{(chapters == 1 ? "" : "s")}");
        else if (before.Events.Any(e => e is MarkerEvent { Suggested: true })) parts.Add("removed its earlier chapters");
        if (after.Summary != before.Summary) parts.Add("wrote a summary");
        if (parts.Count == 0) return "kept everything as it was: your own markers already cover those chapters";
        return parts.Count == 1 ? parts[0] : string.Join(", ", parts.SkipLast(1)) + " and " + parts[^1];
    }

    /// <summary>Title, chapters and summary on their own, from the transcript tab.</summary>
    private async Task WriteWithAssistantAsync()
    {
        await _player.PauseAsync();
        if (!AssistantPanel.Ready)
        {
            await Dialogs.Message(this, "Turn on the AI helper", "On the main screen, open AI helper, type where your Ollama runs and pick a model. Only the transcript's words are sent to it.");
            return;
        }
        var p = _edit.Current;
        var title = Ui.Check("A title", p.Title == new RecordingProject().Title);
        var chapters = Ui.Check(p.Events.Any(e => e is MarkerEvent { Suggested: true }) ? "Chapters (replaces the ones it wrote before)" : "Chapters, with steps for the guide", true);
        var summary = Ui.Check("A summary", string.IsNullOrWhiteSpace(p.Summary));
        if (!await Choose("Write with AI", "Write", Ui.Text($"{AppSettings.Current.AssistantModel} on your Ollama reads the transcript and suggests:", 13, color: Ui.Dim), title, chapters, summary,
            Ui.Text("Your own markers are kept, and one undo takes it all back.", 13, color: Ui.Dim))) return;
        var want = new Request(title.IsChecked == true, summary.IsChecked == true, chapters.IsChecked == true);
        if (!want.Any) return;
        if (await SuggestAsync(p, want) is not { } s) return;
        var before = _edit.Current; var after = Assistant.Apply(before, s);
        var wrote = Wrote(before, after);
        if (after != before) _edit.Apply(after); else { Toast(char.ToUpper(wrote[0]) + wrote[1..] + "."); return; }
        ToastUndo(char.ToUpper(wrote[0]) + wrote[1..] + ".");
        if (s.Summary is not null && _video.Selected is null) ShowSide(false);
    }

    private async Task TranscribeAsync()
    {
        await _player.PauseAsync();
        var p = _edit.Current;
        if (p.AudioTracks.Count == 0) throw new InvalidOperationException("This recording has no sound to transcribe.");
        var models = Transcriber.Models; var ready = SpeechPanel.Preferred(); var settings = AppSettings.Current;
        var language = Ui.Choice(Transcriber.Languages.Select(l => l.Name), Transcriber.Languages.FirstOrDefault(l => l.Code == settings.Language, Transcriber.Languages[0]).Name);
        var track = Ui.Choice(p.AudioTracks.Select(t => t.Name), (p.AudioTracks.FirstOrDefault(t => t.Kind == AudioKind.Microphone) ?? p.AudioTracks[0]).Name);
        // As designed: the models as tiles, each with how long it takes for this recording, or its download size.
        var minutes = Math.Max(0.1, p.Duration.TotalMinutes);
        static string About(SpeechModel m, double minutes)
        {
            var perMinute = m.Name switch { "Tiny" => 0.06, "Base" => 0.12, "Small" => 0.4, "Medium" => 1.2, _ => 2.5 };
            var seconds = Math.Max(5, minutes * perMinute * 60);
            var time = seconds < 60 ? $"~{Math.Round(seconds / 5) * 5:0} s" : $"~{Math.Round(seconds / 60):0} min";
            return m.IsHere ? time : $"Download {(m.Megabytes >= 1000 ? $"{m.Megabytes / 1000.0:0.#} GB" : $"{m.Megabytes} MB")}";
        }
        var picked = ready;
        var tiles = new WrapPanel { ItemSpacing = 6, LineSpacing = 6 };
        var tileButtons = new List<(Button B, SpeechModel M)>();
        foreach (var m in models)
        {
            var b = new Button { Classes = { "card" }, Width = 118, Padding = new Thickness(10, 8), HorizontalContentAlignment = HorizontalAlignment.Left,
                Content = new StackPanel { Spacing = 2, Children = { Ui.Text(m.Name, 14, true), Ui.Text(About(m, minutes), 12, color: Ui.Dim) } } };
            ToolTip.SetTip(b, m.About);
            b.Click += (_, _) => { picked = m; foreach (var (o, om) in tileButtons) o.Classes.Set("on", om == m); };
            b.Classes.Set("on", m == ready); tiles.Children.Add(b); tileButtons.Add((b, m));
        }
        var wordCount = new WordList(AppSettings.Current.Words).Terms.Count;
        var useWords = Ui.Check(wordCount == 0 ? "Use my word list (empty)" : $"Use my word list ({wordCount} word{(wordCount == 1 ? "" : "s")})", wordCount > 0);
        var editWords = Ui.Button("Edit…", async () => await WordListDialog.ShowAsync(this), "Names and terms that should be spelled right").Quiet();
        var words = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { useWords, editWords } };
        if (!await Choose("Write a transcript", "Write transcript", Ui.Labeled("Track", track), Ui.Labeled("Language", language), Ui.Labeled("Model", tiles), words,
                Ui.Text("This happens on your computer; nothing is uploaded. A model is downloaded once, then works offline." +
                    (Captions.Of(p).Any() ? " The current transcript will be replaced; undo brings it back." : ""), 12, color: Ui.Dim))) return;
        var model = new { SelectedItem = (object)picked };
        var chosen = (SpeechModel)model.SelectedItem!; var stream = p.AudioTracks[Math.Max(0, track.SelectedIndex)].StreamIndex;
        var code = Transcriber.Languages[Math.Max(0, language.SelectedIndex)].Code;
        AppSettings.Change(s => s with { Language = code });
        if (!chosen.IsHere) await Dialogs.Progress(this, $"Downloading the {chosen.Name} model ({chosen.Megabytes} MB, first time only)", (progress, ct) => Transcriber.DownloadAsync(chosen, progress, ct));
        List<CaptionEvent> found = [];
        await Dialogs.Progress(this, "Writing the transcript", async (progress, ct) => found = await Transcriber.TranscribeAsync(_file, stream, chosen, code, useWords.IsChecked == true ? new WordList(AppSettings.Current.Words, p.Client) : new WordList("", p.Client), progress, ct), length: p.Duration, doing: "Listening", note: "nothing is uploaded");
        if (found.Count == 0) throw new InvalidOperationException("No speech was found in that track.");
        _edit.Apply(_edit.Current with { Events = [.. _edit.Current.Events.Where(e => e is not CaptionEvent), .. KeepRetakenWords(_edit.Current, found)] });
        ToastUndo("The transcript is ready.");
        ShowSide(true);
    }

    /// <summary>Transcribing hears the original voice, so sentences that were spoken again keep their own words.</summary>
    private static IEnumerable<CaptionEvent> KeepRetakenWords(RecordingProject p, List<CaptionEvent> found)
    {
        var takes = p.Events.OfType<VoiceoverEvent>().ToList();
        bool Retaken(CaptionEvent c) => takes.Any(v => v.IsActiveAt(c.Start + c.Duration / 2));
        return found.Where(c => !Retaken(c)).Concat(p.Events.OfType<CaptionEvent>().Where(Retaken));
    }

    private async Task RetakeAsync(Guid id)
    {
        await _player.PauseAsync();
        if (_edit.Current.Events.FirstOrDefault(e => e.Id == id) is not CaptionEvent c) return;
        var folder = _main.Store.FolderOf(_edit.Current.Id); var name = $"voice-{Guid.NewGuid():N}.wav"; var file = Path.Combine(folder, name);
        var clean = _edit.Current.Events.OfType<VoiceoverEvent>().Where(v => v.Start < c.End && c.Start < v.End).Aggregate(_edit.Current, (p, v) => Voiceovers.Remove(p, v.Id));
        if (await RetakeDialog.ShowAsync(_main, file, c.Text, Timeline.ToOutput(clean, c.End) - Timeline.ToOutput(clean, c.Start)) is not var (length, text)) return;
        var track = _edit.Current.AudioTracks.FirstOrDefault(t => t.Kind == AudioKind.Microphone) ?? _edit.Current.AudioTracks.FirstOrDefault(t => t.Kind != AudioKind.System);
        var volume = track is not null && _waves.TryGetValue(track.StreamIndex, out var peaks) ? await VoiceRecorder.MatchVolumeAsync(file, peaks, c.Start, c.End) * track.Volume : 1;
        var p = Voiceovers.Add(_edit.Current, new VoiceoverEvent { Start = c.Start, Duration = c.Duration, File = name, TakeLength = length, Volume = Math.Round(volume, 2) });
        _edit.Apply(p with { Events = p.Events.Select(e => e.Id == id ? c with { Text = text } : e).ToList() });
        ToastUndo("Your new take is in.");
        await SeekAsync(c.Start);
    }

    private IReadOnlyList<CursorSample>? LoadCursor(RecordingProject p)
    {
        if (p.CursorTrack is null) return null;
        try { return JsonSerializer.Deserialize<List<CursorSample>>(File.ReadAllText(Path.Combine(_main.Store.FolderOf(p.Id), Path.GetFileName(p.CursorTrack)))); }
        catch (Exception e) when (e is IOException or JsonException) { return null; }
    }

    private async Task AnalyseAsync()
    {
        try
        {
            foreach (var t in _edit.Current.AudioTracks)
            {
                var peaks = _waves[t.StreamIndex] = await MediaAnalysis.WaveformAsync(_file, t.StreamIndex, _closed.Token);
                _timeline.SetWave(t.StreamIndex, peaks);
                if (t.Kind == AudioKind.Microphone && peaks.Length > 50 && peaks.Max() < 0.003) Toast("The microphone recorded only silence. Check which one is selected before the next recording.");
            }
            _timeline.SetThumbnails(await Task.Run(() => MediaAnalysis.ThumbnailsAsync(_edit.Current, _file, 16, ct: _closed.Token)));
        }
        catch (OperationCanceledException) { }
        catch (MediaException e) { Toast(e.Message); }
    }

    // ---- playback ----
    private void ShowFrame()
    {
        Interlocked.Exchange(ref _frameQueued, 0);
        if (_latest is not { } f || _closed.IsCancellationRequested) return;
        _video.Playing = _player.IsPlaying;
        _video.Show(f);
        UpdateTime();
    }
    private void UpdateTime()
    {
        _timeline.SetPosition(_player.Position, _player.IsPlaying);
        if (_side.Content == _transcript) _transcript.Follow(_player.Position, _player.IsPlaying);
        var total = Timeline.OutputDuration(_edit.Current);
        _time.Text = TimeText.Format(Timeline.ToOutput(_edit.Current, _player.Position));
        _length.Text = "of " + TimeText.Format(total) + (_edit.Current.Duration - total > TimeSpan.FromSeconds(0.1) ? $", {TimeText.Format(_edit.Current.Duration - total)} cut" : "");
    }
    private async Task TogglePlay() { if (_player.IsPlaying) { await _player.PauseAsync(); _player.ShowCurrent(); } else { ChooseTool(null); _player.Play(); } }
    private async Task SeekAsync(TimeSpan t) { await _player.SeekAsync(t); UpdateTime(); }

    // ---- editing ----
    private void OnEdited()
    {
        _unsaved = true; _saved.Text = "Saving…"; _autosave.Stop(); _autosave.Start();
        if (_video.Selected is { } id && _edit.Current.Events.All(e => e.Id != id)) { _video.Selected = _timeline.Selected = null; ShowInspector(); }
        else if (!_fromInspector) ShowInspector();
        if (!_player.IsPlaying) _video.Compose();
        _ = _player.UpdateAsync(_edit.Current);
        _timeline.InvalidateMeasure(); _timeline.InvalidateVisual();
        RefreshButtons(); UpdateTime();
        if (_side.Content == _transcript) _transcript.Refresh();
    }
    private void RefreshButtons()
    {
        _undo.IsEnabled = _edit.CanUndo; _redo.IsEnabled = _edit.CanRedo;
        foreach (var b in _toolButtons.Values) b.Classes.Set("on", _video.Tool is { } t && _toolButtons[t] == b);
    }
    private void ChooseTool(string? tool)
    {
        _video.Tool = tool;
        if (tool is not null) { if (_player.IsPlaying) _ = TogglePlay(); Select(null, null); }
        _video.Cursor = tool is null ? Cursor.Default : new Cursor(StandardCursorType.Cross);
        _video.Compose(); RefreshButtons(); ShowTip();
    }
    private void Select(Guid? id, int? clip)
    {
        _video.Selected = _timeline.Selected = id; _timeline.SelectedClip = clip;
        if (id is not null && _side.Content == _transcript) ShowSide(false);
        ShowInspector(); _timeline.InvalidateVisual(); _video.Compose();
    }

    private void OnDrawn(string tool, Point a, Point b)
    {
        double x = Math.Min(a.X, b.X), y = Math.Min(a.Y, b.Y), w = Math.Abs(a.X - b.X), h = Math.Abs(a.Y - b.Y);
        var at = _player.Position; var left = _edit.Current.Duration - at;
        var length = TimeSpan.FromSeconds(Math.Clamp(left.TotalSeconds, 0.1, 3));
        if (left < TimeSpan.FromSeconds(0.5)) { at = _edit.Current.Duration - TimeSpan.FromSeconds(Math.Min(0.5, _edit.Current.Duration.TotalSeconds)); length = _edit.Current.Duration - at; }
        EditorEvent? e;
        if (tool == "Zoom")
        {
            if (w < 0.02 && h < 0.02) return;
            var size = Math.Clamp(Math.Max(w, h), 1 / 6.0, 0.95);
            var v = new CameraView(x + w / 2, y + h / 2, 1 / size).Clamped();
            e = new ZoomEvent { Start = at, Duration = length, CenterX = v.X, CenterY = v.Y, Scale = v.Scale };
        }
        else
        {
            var shape = tool switch { "Box" => AnnotationShape.Rectangle, _ => Enum.Parse<AnnotationShape>(tool) };
            if (shape == AnnotationShape.Step && Math.Max(w, h) < 0.01) { w = 0.04; h = w * _edit.Current.Width / _edit.Current.Height; x = a.X - w / 2; y = a.Y - h / 2; } // one click is enough
            if (shape == AnnotationShape.Text && Math.Max(w, h) < 0.01) { w = 0.22; h = 0.08; }
            if (Math.Max(w, h) < 0.005) return;
            var arrow = shape == AnnotationShape.Arrow;
            e = new AnnotationEvent
            {
                Shape = shape, Start = at, Duration = length, X = arrow ? a.X : x, Y = arrow ? a.Y : y, Width = arrow ? b.X - a.X : w, Height = arrow ? b.Y - a.Y : h,
                Color = shape == AnnotationShape.Mask ? "#111111" : _color,
                Text = shape == AnnotationShape.Text ? "Text" : null
            };
        }
        if (!AppSettings.Current.SeenEditorTip) AppSettings.Change(x => x with { SeenEditorTip = true });
        _edit.AddEvent(e);
        ChooseTool(null);
        Select(e.Id, null);
    }

    private void AddMarker()
    {
        var m = new MarkerEvent { Start = _player.Position, Label = $"Step {_edit.Current.Events.OfType<MarkerEvent>().Count() + 1}" };
        _edit.AddEvent(m); Select(m.Id, null);
    }
    private void Split() { _edit.Apply(Timeline.Split(_edit.Current, _player.Position)); Select(null, Timeline.IndexAt(_edit.Current, _player.Position)); }
    private void SuggestZooms()
    {
        if (!_edit.Current.Events.OfType<ClickEvent>().Any()) throw new InvalidOperationException("This recording has no mouse clicks in it. Clicks are noted on Windows and X11 only; with Wayland or imported videos, use the Zoom tool.");
        _edit.Apply(Camera.AddAutomaticZooms(_edit.Current));
    }
    private void CutSilences()
    {
        var mic = _edit.Current.AudioTracks.FirstOrDefault(t => t.Kind == AudioKind.Microphone) ?? _edit.Current.AudioTracks.FirstOrDefault() ?? throw new InvalidOperationException("This recording has no sound.");
        if (!_waves.TryGetValue(mic.StreamIndex, out var peaks)) throw new InvalidOperationException("The sound is still being analysed. Try again in a moment.");
        if (peaks.Length == 0 || peaks.Max() < 0.02) throw new InvalidOperationException("The whole track is silent, so there is nothing to keep.");
        var p = _edit.Current; var n = 0;
        foreach (var (from, to) in MediaAnalysis.Silences(peaks)) { p = Timeline.RemoveRange(p, from, to); n++; }
        _edit.Apply(p);
        if (n == 0) Toast("No long pauses found."); else ToastUndo($"Cut {n} pause{(n == 1 ? "" : "s")}.");
    }
    private void DeleteSelected()
    {
        if (_video.Selected is { } id) { if (_edit.Current.Events.Any(e => e.Id == id && e is VoiceoverEvent)) _edit.Apply(Voiceovers.Remove(_edit.Current, id)); else _edit.RemoveEvent(id); }
        else if (_timeline.SelectedClip is { } i) _edit.Apply(Timeline.Update(_edit.Current, i, c => c with { Removed = !c.Removed }));
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox) return;
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control); var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        Action? act = (e.Key, ctrl) switch
        {
            (Key.Z, true) => shift ? _edit.Redo : _edit.Undo,
            (Key.F, true) => ShowFind,
            (Key.E, true) => () => _ = Ui.Guard(this, ExportAsync),
            (Key.Y, true) => _edit.Redo,
            (Key.Space, false) => () => _ = TogglePlay(),
            (Key.Left, false) => () => _ = shift ? SeekAsync(_player.Position - TimeSpan.FromSeconds(1)) : _player.StepAsync(-1),
            (Key.Right, false) => () => _ = shift ? SeekAsync(_player.Position + TimeSpan.FromSeconds(1)) : _player.StepAsync(1),
            (Key.Home, false) => () => _ = SeekAsync(TimeSpan.Zero),
            (Key.End, false) => () => _ = SeekAsync(_edit.Current.Duration),
            (Key.Delete or Key.Back, false) => DeleteSelected,
            (Key.M, false) => AddMarker,
            (Key.S, false) => Split,
            (Key.I, false) => () => _edit.Apply(Timeline.TrimStart(_edit.Current, _player.Position)),
            (Key.O, false) => () => _edit.Apply(Timeline.TrimEnd(_edit.Current, _player.Position)),
            (>= Key.D1 and <= Key.D7, false) => () => ChooseTool(Rail[e.Key - Key.D1].Tool),
            (Key.Escape, false) => () => { ChooseTool(null); Select(null, null); },
            _ => null
        };
        if (act is null) return;
        act(); e.Handled = true;
    }

    // ---- inspector ----
    private void Change<T>(Guid id, Func<T, EditorEvent> change, string key) where T : EditorEvent
    {
        if (_edit.Current.Events.FirstOrDefault(e => e.Id == id) is not T e) return;
        _fromInspector = true;
        try { _edit.ReplaceEvent(change(e), key + id); } finally { _fromInspector = false; }
    }
    private void ChangeTrack(int i, Func<AudioTrack, AudioTrack> change, string key)
    {
        _fromInspector = true;
        try { _edit.Apply(_edit.Current with { AudioTracks = _edit.Current.AudioTracks.Select((t, n) => n == i ? change(t) : t).ToList() }, key + i); } finally { _fromInspector = false; }
    }

    // Pieces of the Details panel, as drawn in the design.
    private static TextBlock Caption(string text) => new() { Text = text.ToUpperInvariant(), Classes = { "section" }, Margin = new Thickness(0, 8, 0, 0) };
    private static Control Pair(string label, Control right)
    {
        right.VerticalAlignment = VerticalAlignment.Center;
        var d = new DockPanel { MinHeight = 34, Children = { right, new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap } } };
        DockPanel.SetDock(right, Dock.Right);
        return d;
    }
    private static ToggleSwitch Switch(string name, bool value, Action<bool> changed)
    {
        var t = new ToggleSwitch { IsChecked = value, OnContent = null, OffContent = null, MinWidth = 0 };
        Avalonia.Automation.AutomationProperties.SetName(t, name);
        t.IsCheckedChanged += (_, _) => changed(t.IsChecked == true);
        return t;
    }
    /// <summary>A caption with its value on the right, and a slider under both.</summary>
    private static Control Amount(string label, double value, double min, double max, Func<double, string> show, Action<double> changed)
    {
        var shown = new TextBlock { Text = show(value), FontSize = 12, Foreground = AppTheme.Text2, FontFeatures = Ui.Digits };
        var head = new DockPanel { Children = { shown, Caption(label) } }; DockPanel.SetDock(shown, Dock.Right); shown.VerticalAlignment = VerticalAlignment.Bottom;
        var slider = new Slider { Minimum = min, Maximum = max, Value = value, Margin = new Thickness(0, -6, 0, -6) };
        Avalonia.Automation.AutomationProperties.SetName(slider, label);
        slider.PropertyChanged += (_, e) => { if (e.Property == Avalonia.Controls.Primitives.RangeBase.ValueProperty) { shown.Text = show(slider.Value); changed(slider.Value); } };
        return new StackPanel { Children = { head, slider } };
    }
    /// <summary>Choices shown as tiles with a small picture: Box / Circle, Outline / Tinted / Highlight.</summary>
    private static Control Tiles<T>(IEnumerable<(T Value, string Name, Control Picture)> options, T current, Action<T> pick)
    {
        var list = options.ToList();
        var g = new Grid { ColumnSpacing = 8 };
        for (var i = 0; i < list.Count; i++)
        {
            g.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            var (value, name, picture) = list[i];
            picture.HorizontalAlignment = HorizontalAlignment.Center;
            var b = new Button { Classes = { "card" }, Height = 58, Content = new StackPanel { Spacing = 5, VerticalAlignment = VerticalAlignment.Center, Children = { picture, new TextBlock { Text = name, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, Foreground = AppTheme.Text2 } } } };
            b.Classes.Set("on", Equals(value, current));
            Avalonia.Automation.AutomationProperties.SetName(b, name);
            var v = value;
            b.Click += (_, _) => pick(v);
            Grid.SetColumn(b, i); g.Children.Add(b);
        }
        return g;
    }
    private static Control Swatch(string colour, BoxStyle style, bool circle = false)
    {
        var c = Color.Parse(colour);
        return style switch
        {
            BoxStyle.Highlight => new Border { Width = 26, Height = 14, CornerRadius = new CornerRadius(circle ? 7 : 2), Background = new SolidColorBrush(c, 0.55) },
            BoxStyle.Tinted => new Border { Width = 26, Height = 14, CornerRadius = new CornerRadius(circle ? 7 : 2), BorderThickness = new Thickness(1.6), BorderBrush = new SolidColorBrush(c), Background = new SolidColorBrush(c, 0.25) },
            _ => new Border { Width = 26, Height = 14, CornerRadius = new CornerRadius(circle ? 7 : 2), BorderThickness = new Thickness(1.6), BorderBrush = new SolidColorBrush(c) },
        };
    }

    private void ShowInspector()
    {
        var items = _inspector.Children; items.Clear();
        _inspector.Spacing = 10;
        var p = _edit.Current;
        _captionsToggle.IsVisible = Captions.Of(p).Any();
        _captionsToggle.Classes.Set("on", p.BurnCaptions);
        _captionsToggle.Foreground = p.BurnCaptions ? AppTheme.Text : AppTheme.Text3;
        var e = _video.Selected is { } sel ? p.Events.FirstOrDefault(x => x.Id == sel) : null;
        if (e is not null)
        {
            var id = e.Id;
            var name = e switch { AnnotationEvent a => a.Shape switch { AnnotationShape.Rectangle => "Box", AnnotationShape.Circle => "Circle", AnnotationShape.Step => "Step", AnnotationShape.Arrow => "Arrow", AnnotationShape.Text => "Text", AnnotationShape.Spotlight => "Spotlight", _ => "Hidden area" }, ZoomEvent => "Zoom", MarkerEvent => "Marker", CaptionEvent => "Caption", VoiceoverEvent => "New take", KeyEvent => "Shortcut", CameraEvent => "Camera", _ => "Item" };
            var icon = e switch { AnnotationEvent a => a.Shape switch { AnnotationShape.Rectangle => Icons.Box, AnnotationShape.Circle => Icons.Circle, AnnotationShape.Step => Icons.Step, AnnotationShape.Arrow => Icons.Arrow, AnnotationShape.Text => Icons.Text, AnnotationShape.Spotlight => Icons.Spotlight, _ => Icons.Hide }, ZoomEvent => Icons.Zoom, MarkerEvent => Icons.Marker, CaptionEvent => Icons.Captions, KeyEvent => Icons.Keyboard, CameraEvent => Icons.Camera, _ => Icons.Mic };
            var tile = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(7), Background = AppTheme.Surface2, BorderBrush = AppTheme.BorderStrong, BorderThickness = new Thickness(1),
                Child = Ui.Icon(icon, 15, e is AnnotationEvent { IsRedaction: false } an && Color.TryParse(an.Color, out var ac) && an.Color != "#111111" ? new SolidColorBrush(ac) : AppTheme.Text) };
            ((Control)tile.Child).HorizontalAlignment = HorizontalAlignment.Center;
            var remove = Ui.IconButton(Icons.Trash, "Delete  Delete key", DeleteSelected, 16); remove.Classes.Add("small");
            var head = new DockPanel { Children = { remove, tile, new TextBlock { Text = name, FontWeight = FontWeight.Bold, FontSize = 15, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) } } };
            DockPanel.SetDock(remove, Dock.Right); DockPanel.SetDock(tile, Dock.Left);
            items.Add(head);

            if (e is VoiceoverEvent take)
            {
                items.Add(Ui.Text($"{take.TakeLength.TotalSeconds:0.0} s of new speech at {TimeText.Format(take.Start)}." + (take.SlowedPicture ? " The picture slows down here to fit it." : ""), 12, color: Ui.Dim));
                items.Add(Amount("Volume", take.Volume * 100, 0, 400, v => $"{v:0}%", v => Change<VoiceoverEvent>(take.Id, x => x with { Volume = Math.Round(v) / 100 }, "take")));
                items.Add(Ui.Button("Go back to the original voice", DeleteSelected, "Delete key"));
                return;
            }
        }
        switch (e)
        {
            case AnnotationEvent a:
                if (a.Shape is AnnotationShape.Rectangle or AnnotationShape.Circle)
                {
                    items.Add(Caption("Shape"));
                    items.Add(Tiles([(AnnotationShape.Rectangle, "Box", Swatch(a.Color, BoxStyle.Outline)), (AnnotationShape.Circle, "Circle", Swatch(a.Color, BoxStyle.Outline, true))], a.Shape,
                        v => { Change<AnnotationEvent>(a.Id, x => x with { Shape = v }, "shape"); Dispatcher.UIThread.Post(ShowInspector); }));
                    items.Add(Caption("Style"));
                    var round = a.Shape == AnnotationShape.Circle;
                    items.Add(Tiles([(BoxStyle.Outline, "Outline", Swatch(a.Color, BoxStyle.Outline, round)), (BoxStyle.Tinted, "Tinted", Swatch(a.Color, BoxStyle.Tinted, round)), (BoxStyle.Highlight, "Highlight", Swatch(a.Style == BoxStyle.Highlight ? a.Color : AppTheme.Highlight, BoxStyle.Highlight, round))], a.Style,
                        v => { Change<AnnotationEvent>(a.Id, x => x with { Style = v, Color = v == BoxStyle.Highlight && x.Style != BoxStyle.Highlight ? AppTheme.Highlight : x.Color }, "style"); Dispatcher.UIThread.Post(ShowInspector); }));
                }
                if (a.IsRedaction)
                {
                    items.Add(Caption("Hide with"));
                    items.Add(Tiles([(AnnotationShape.Mask, "Cover", (Control)Ui.Icon(Icons.Mask, 18)), (AnnotationShape.Blur, "Blur", Ui.Icon(Icons.Blur, 18)), (AnnotationShape.Pixelate, "Pixelate", Ui.Icon(Icons.Pixelate, 18))], a.Shape,
                        v => { Change<AnnotationEvent>(a.Id, x => x with { Shape = v }, "style"); Dispatcher.UIThread.Post(ShowInspector); }));
                }
                if (a.Shape is AnnotationShape.Step)
                {
                    var stepLabel = new TextBox { Text = Steps.Label(a), Watermark = "Optional, like “Click Save”" };
                    stepLabel.TextChanged += (_, _) => { if (stepLabel.Text != Steps.Label(a)) Change<AnnotationEvent>(a.Id, x => x with { Text = stepLabel.Text }, "text"); };
                    items.Add(Caption($"Step {Steps.Number(_edit.Current.Events, a)} label")); items.Add(stepLabel);
                    items.Add(Ui.Text("Steps number themselves in the order they appear, so moving or deleting one renumbers the rest.", 12, color: Ui.Faint));
                }
                if (a.Shape is AnnotationShape.Text)
                {
                    var box = new TextBox { Text = a.Text, AcceptsReturn = a.Shape == AnnotationShape.Text, TextWrapping = TextWrapping.Wrap };
                    box.TextChanged += (_, _) => { if (box.Text != a.Text) Change<AnnotationEvent>(a.Id, x => x with { Text = box.Text }, "text"); };
                    items.Add(Caption("Text")); items.Add(box);
                }
                if (a.Shape is not (AnnotationShape.Blur or AnnotationShape.Pixelate or AnnotationShape.Spotlight))
                {
                    var swatches = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                    foreach (var c in a.Style == BoxStyle.Highlight ? [AppTheme.Highlight, .. AppTheme.Markup.Take(5)] : AppTheme.Markup)
                    {
                        var chosen = string.Equals(a.Color, c, StringComparison.OrdinalIgnoreCase);
                        var dot = new Avalonia.Controls.Shapes.Ellipse { Width = 22, Height = 22, Fill = new SolidColorBrush(Color.Parse(c)), Stroke = AppTheme.BorderStrong, StrokeThickness = 1 };
                        var ring = new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(15), BorderThickness = new Thickness(2), BorderBrush = chosen ? AppTheme.Text : Brushes.Transparent, Child = dot };
                        var b = new Button { Classes = { "ghost" }, Width = 32, Height = 32, Padding = new Thickness(0), CornerRadius = new CornerRadius(16), Content = ring };
                        Avalonia.Automation.AutomationProperties.SetName(b, "Colour " + c);
                        b.Click += (_, _) => { if (a.Shape != AnnotationShape.Mask && a.Style != BoxStyle.Highlight) _color = c; Change<AnnotationEvent>(a.Id, x => x with { Color = c }, "color"); ShowInspector(); };
                        swatches.Children.Add(b);
                    }
                    items.Add(Caption("Colour")); items.Add(new WrapPanel { Children = { swatches } });
                }
                if (a.Shape is AnnotationShape.Rectangle or AnnotationShape.Circle or AnnotationShape.Arrow && a.Style != BoxStyle.Highlight)
                    items.Add(Amount("Thickness", a.Thickness, 1, 24, v => $"{v:0} px", v => Change<AnnotationEvent>(a.Id, x => x with { Thickness = Math.Round(v) }, "thickness")));
                if (a.IsRedaction)
                {
                    // As designed: where it came from, Solid / Blur / Pixelate, use that for all covers, and whether it follows text.
                    if (!string.IsNullOrEmpty(a.Text))
                        items.Add(new Border { Classes = { "notice" }, Padding = new Thickness(12, 10), Child = new StackPanel { Spacing = 3, Children = {
                            Ui.Text($"Found by reading the screen: {a.Text.ToLowerInvariant()}", 13, true),
                            Ui.Text("Play through it to check. Anything that scrolls or moves may need a bigger box or more time.", 12, color: Ui.Dim) } } });
                    var style = new Grid { ColumnDefinitions = new("*,*,*"), ColumnSpacing = 3 };
                    foreach (var (shape, text, col) in new[] { (AnnotationShape.Mask, "Solid", 0), (AnnotationShape.Blur, "Blur", 1), (AnnotationShape.Pixelate, "Pixelate", 2) })
                    {
                        var b = new Button { Classes = { "tab" }, Content = text, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
                        b.Classes.Set("on", a.Shape == shape);
                        b.Click += (_, _) => { Change<AnnotationEvent>(a.Id, x => x with { Shape = shape }, "cover-style"); ShowInspector(); };
                        Grid.SetColumn(b, col); style.Children.Add(b);
                    }
                    items.Add(Caption("Style")); items.Add(new Border { Classes = { "track" }, Child = style });
                    var others = _edit.Current.Events.OfType<AnnotationEvent>().Count(o => o.IsRedaction && o.Id != a.Id && o.Shape != a.Shape);
                    if (others > 0)
                        items.Add(Ui.Button($"Use this style for all covers ({others} more)", () => _edit.Apply(_edit.Current with { Events = _edit.Current.Events.Select(e => e is AnnotationEvent o && o.IsRedaction ? o with { Shape = a.Shape } : e).ToList() })).Quiet());
                    if (a.Path is { Count: > 1 }) items.Add(Ui.Text("Follows the text when it scrolls. On a sudden jump it briefly covers both places.", 12, color: Ui.Faint));
                }
                if (a.Shape is AnnotationShape.Blur or AnnotationShape.Pixelate) items.Add(Ui.Text("For passwords or client data, Solid is safest: it removes what’s underneath completely.", 12, color: Ui.Dim));
                break;
            case ZoomEvent z:
                items.Add(Amount("Strength", z.Scale, 1.05, 6, v => $"{v:0.0}×", v => Change<ZoomEvent>(z.Id, x => x with { Scale = v, Automatic = false }, "scale")));
                var sharp = Framing.SharpZoom(_edit.Current);
                items.Add(Ui.Text(z.Scale <= sharp + 0.05
                    ? $"Pin-sharp in a 1080p video: this recording has the pixels for up to {sharp:0.0}×."
                    : sharp < 1.2 ? $"This recording is {_edit.Current.Height}p, so in a 1080p video every zoom enlarges it and gets a little soft. The less zoom, the sharper. Recording a bigger screen helps."
                    : $"Softer above {sharp:0.0}×: past that this recording has no more detail, so it’s enlarged. Pick {sharp:0.0}× or less for pin-sharp text.", 12, color: z.Scale <= sharp + 0.05 ? Ui.Faint : Ui.Dim));
                items.Add(Amount("Movement", z.EaseSeconds, 0.1, 2, v => $"{v:0.0} s", v => Change<ZoomEvent>(z.Id, x => x with { EaseSeconds = v, Automatic = false }, "ease")));
                if (_cursor is { Count: > 0 }) items.Add(Pair("Follow the pointer", Switch("Follow the pointer", z.FollowCursor, v => Change<ZoomEvent>(z.Id, x => x with { FollowCursor = v, Automatic = false }, "follow"))));
                items.Add(Ui.Text("Drag the outlined area on the picture to move it, or its corners to resize it.", 12, color: Ui.Faint));
                break;
            case MarkerEvent m:
                var label = new TextBox { Text = m.Label }; label.TextChanged += (_, _) => { if (label.Text != m.Label) Change<MarkerEvent>(m.Id, x => x with { Label = label.Text ?? "" }, "label"); };
                var notes = new TextBox { Text = m.Notes, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 90 }; notes.TextChanged += (_, _) => { if ((notes.Text ?? "") != (m.Notes ?? "")) Change<MarkerEvent>(m.Id, x => x with { Notes = notes.Text }, "notes"); };
                items.Add(Caption("Chapter title")); items.Add(label); items.Add(Caption("Step for the guide")); items.Add(notes);
                if (Captions.SaidAt(p, m) is { Length: > 0 } said) { var use = Ui.Button("Use what was said", () => { Change<MarkerEvent>(m.Id, x => x with { Notes = said }, "said"); ShowInspector(); }, said); use.Classes.Add("small"); items.Add(use); }
                break;
            case CameraEvent ce:
                items.Add(Caption("Here the camera is"));
                var showing = new Grid { ColumnDefinitions = new("*,*"), ColumnSpacing = 3 };
                foreach (var (hidden, text, col) in new[] { (true, "Hidden", 0), (false, "Shown large", 1) })
                {
                    var b = new Button { Classes = { "tab" }, Content = text, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
                    b.Classes.Set("on", ce.Hidden == hidden);
                    b.Click += (_, _) => { Change<CameraEvent>(ce.Id, x => x with { Hidden = hidden }, "camera"); ShowInspector(); };
                    Grid.SetColumn(b, col); showing.Children.Add(b);
                }
                items.Add(new Border { Classes = { "track" }, Child = showing });
                break;
            case KeyEvent k:
                var keys = new TextBox { Text = k.Keys }; keys.TextChanged += (_, _) => { if (keys.Text != k.Keys) Change<KeyEvent>(k.Id, x => x with { Keys = keys.Text ?? "" }, "keys"); };
                items.Add(Caption("Keys")); items.Add(keys);
                items.Add(Ui.Text("Shown as key badges. Write each key between + signs, like Ctrl+Shift+S.", 12, color: Ui.Faint));
                break;
            case CaptionEvent c:
                var words = new TextBox { Text = c.Text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 80 }; words.TextChanged += (_, _) => { if (words.Text != c.Text) Change<CaptionEvent>(c.Id, x => x with { Text = words.Text ?? "" }, "caption"); };
                items.Add(Caption("Words")); items.Add(words);
                items.Add(Ui.Row(Ui.Button("Re-record…", () => RetakeAsync(c.Id), "The new take replaces the original voice").With(Icons.Mic), Ui.Button("Cut", () => _edit.Apply(Timeline.RemoveRange(_edit.Current, c.Start, c.End)), "Remove it from the finished video").With(Icons.Cut)));
                break;
        }
        if (e is not null)
        {
            // Timing, and the fade, for everything that is shown for a while.
            items.Add(Caption("Timing"));
            Control Time(string label, TimeSpan value, Func<TimeSpan, bool> set)
            {
                var f = Ui.Field(TimeText.Format(value), s => TimeText.TryParse(s, out var t) && set(t));
                f.FontFeatures = Ui.Digits;
                return new StackPanel { Spacing = 4, Children = { new TextBlock { Text = label, FontSize = 12, Foreground = AppTheme.Text3 }, f } };
            }
            var id = e.Id;
            var starts = Time(e is MarkerEvent ? "At" : "Starts", e.Start, t =>
            {
                if (t >= p.Duration) return false;
                Change<EditorEvent>(id, x => x is MarkerEvent ? x with { Start = t } : x.End - t is var left && left >= TimeSpan.FromSeconds(0.1) ? x with { Start = t, Duration = left } : x with { Start = t, Duration = Min(x.Duration, p.Duration - t) }, "start"); return true;
            });
            var timing = new Grid { ColumnDefinitions = new("*,*"), ColumnSpacing = 10, Children = { starts } };
            if (e is not MarkerEvent)
            {
                var ends = Time("Ends", e.End, t =>
                {
                    if (_edit.Current.Events.First(x => x.Id == id).Start + TimeSpan.FromSeconds(0.1) > t) return false;
                    Change<EditorEvent>(id, x => x with { Duration = Min(t, p.Duration) - x.Start }, "end"); return true;
                });
                Grid.SetColumn(ends, 1); timing.Children.Add(ends);
            }
            items.Add(timing);
            var here = Ui.Button("Set to playhead", () =>
            {
                var t = _player.Position;
                Change<EditorEvent>(id, x => x with { Start = t, Duration = x is MarkerEvent ? x.Duration : Min(x.Duration, p.Duration - t) }, "here"); ShowInspector();
            }, "Moves it so it starts where the playhead is, keeping its length");
            here.Classes.Add("ghost"); here.Classes.Add("small"); here.HorizontalAlignment = HorizontalAlignment.Left;
            items.Add(here);
            if (e is AnnotationEvent { IsRedaction: false } fa)
            {
                items.Add(Caption("Fade"));
                items.Add(Pair("Fade in and out", Switch("Fade in and out", fa.Animate, v => Change<AnnotationEvent>(fa.Id, x => x with { Animate = v }, "fade"))));
            }
            return;
        }

        if (_timeline.SelectedClip is { } i && i < Timeline.ClipsOf(p).Count)
        {
            var clip = Timeline.ClipsOf(p)[i];
            items.Add(new TextBlock { Text = clip.Removed ? "Cut part" : "Part of the video", FontWeight = FontWeight.Bold, FontSize = 15 });
            items.Add(Ui.Text($"{TimeText.Format(clip.Start)} to {TimeText.Format(clip.End)}", 12, color: Ui.Faint));
            items.Add(Caption("Speed"));
            items.Add(Ui.Choice(new[] { 0.5, 1, 1.25, 1.5, 2, 4, 8 }, clip.Speed, v => _edit.Apply(Timeline.Update(_edit.Current, i, c => c with { Speed = v }))));
            items.Add(Ui.Button(clip.Removed ? "Put back" : "Cut this part", DeleteSelected, "Delete key"));
            return;
        }

        // Nothing selected: the recording itself, and its sound.
        items.Add(Caption("Recording"));
        var title = Ui.Field(p.Title, t => { if (string.IsNullOrWhiteSpace(t)) return false; _fromInspector = true; try { _edit.Apply(_edit.Current with { Title = t.Trim() }, "title"); } finally { _fromInspector = false; } return true; });
        items.Add(new StackPanel { Spacing = 4, Children = { new TextBlock { Text = "Title", FontSize = 12, Foreground = AppTheme.Text3 }, title } });
        var client = new Button { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(11, 0),
            Content = new DockPanel { Children = { Ui.Icon(Icons.Down, 14, AppTheme.Text3), new TextBlock { Text = string.IsNullOrWhiteSpace(p.Client) ? "No client" : p.Client, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.Normal } } } };
        DockPanel.SetDock(((DockPanel)client.Content).Children[0], Dock.Right);
        client.Flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedLeft, Content = new ClientPicker(_main.Store, () => _edit.Current.Client, c => { client.Flyout?.Hide(); SetClient(c); }) };
        items.Add(new StackPanel { Spacing = 4, Children = { new TextBlock { Text = "Client", FontSize = 12, Foreground = AppTheme.Text3 }, client } });
        var about = Ui.Field(p.Summary ?? "", t => { _fromInspector = true; try { _edit.Apply(_edit.Current with { Summary = string.IsNullOrWhiteSpace(t) ? null : t.Trim() }, "summary"); } finally { _fromInspector = false; } return true; });
        about.AcceptsReturn = true; about.TextWrapping = TextWrapping.Wrap; about.MinHeight = 64; about.Watermark = "A few sentences about the video. Goes at the top of the guide.";
        items.Add(new StackPanel { Spacing = 4, Children = { new TextBlock { Text = "Summary", FontSize = 12, Foreground = AppTheme.Text3 }, about } });
        if (Captions.Of(p).Any()) items.Add(Pair("Show captions in the video", Switch("Show captions in the video", p.BurnCaptions, v => _edit.Apply(_edit.Current with { BurnCaptions = v }))));
        if (p.Events.OfType<KeyEvent>().Any()) items.Add(Pair("Show keyboard shortcuts", Switch("Show keyboard shortcuts", p.ShowKeys, v => _edit.Apply(_edit.Current with { ShowKeys = v }))));
        if (p.Events.OfType<ClickEvent>().Any()) items.Add(Pair("Show mouse clicks", Switch("Show mouse clicks", p.ShowClicks, v => _edit.Apply(_edit.Current with { ShowClicks = v }))));

        // A background and a frame around the recording, and the video's shape.
        {
            var f = p.Frame;
            void SetFrame(Func<FrameStyle, FrameStyle> change, string key, bool redraw = false)
            {
                _fromInspector = true;
                try { _edit.Apply(_edit.Current with { Frame = change(_edit.Current.Frame) }, "frame-" + key); } finally { _fromInspector = false; }
                if (redraw) ShowInspector();
            }
            items.Add(Caption("Background"));
            var row = new WrapPanel { ItemSpacing = 6, LineSpacing = 6 };
            Button Swatch(IBrush fill, string name, bool chosen, Action pick)
            {
                var dot = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Background = fill, BorderBrush = AppTheme.BorderStrong, BorderThickness = new Thickness(1) };
                var ring = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(17), BorderThickness = new Thickness(2), BorderBrush = chosen ? AppTheme.Text : Brushes.Transparent, Child = dot };
                var b = new Button { Classes = { "ghost" }, Width = 36, Height = 36, Padding = new Thickness(0), CornerRadius = new CornerRadius(18), Content = ring };
                ToolTip.SetTip(b, name); Avalonia.Automation.AutomationProperties.SetName(b, "Background: " + name);
                b.Click += (_, _) => pick();
                return b;
            }
            var none = Swatch(Brushes.Transparent, "None", f.Backdrop == Backdrop.None, () => SetFrame(x => x with { Backdrop = Backdrop.None }, "bg", true));
            ((Border)((Border)none.Content!).Child!).Child = Ui.Icon(Icons.Close, 14, AppTheme.Text3);
            row.Children.Add(none);
            for (var w = 0; w < Framing.Wallpapers.Length; w++)
            {
                var (name, colors) = Framing.Wallpapers[w]; var k = w;
                var stops = new GradientStops(); for (var c = 0; c < colors.Length; c++) stops.Add(new GradientStop(Color.Parse(colors[c]), colors.Length == 1 ? 0 : c / (double)(colors.Length - 1)));
                row.Children.Add(Swatch(new LinearGradientBrush { StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative), GradientStops = stops },
                    name, f.Backdrop == Backdrop.Wallpaper && f.Wallpaper == k, () => SetFrame(x => x with { Backdrop = Backdrop.Wallpaper, Wallpaper = k }, "bg", true)));
            }
            foreach (var (c, name) in new[] { ("#0E0E10", "Black"), ("#F2F2F4", "White") })
                row.Children.Add(Swatch(new SolidColorBrush(Color.Parse(c)), name, f.Backdrop == Backdrop.Color && f.Color == c, () => SetFrame(x => x with { Backdrop = Backdrop.Color, Color = c }, "bg", true)));
            items.Add(row);
            if (f.Backdrop != Backdrop.None)
            {
                items.Add(Amount("Padding", f.Padding * 100, 0, 20, v => $"{v:0}%", v => SetFrame(x => x with { Padding = Math.Round(v) / 100 }, "pad")));
                items.Add(Amount("Corners", f.Corners * 1000, 0, 60, v => v < 0.5 ? "Square" : $"{v / 10:0.0}%", v => SetFrame(x => x with { Corners = Math.Round(v) / 1000 }, "round")));
                items.Add(Pair("Shadow", Switch("Shadow", f.Shadow, v => SetFrame(x => x with { Shadow = v }, "shadow"))));
            }
            items.Add(Caption("Video shape"));
            var shapes = new Grid { ColumnSpacing = 4 };
            (AspectRatio A, string Name, string Tip)[] options = [(AspectRatio.Auto, "Auto", "The recording's own shape"), (AspectRatio.Wide, "16:9", "YouTube and presentations"), (AspectRatio.Square, "1:1", "Square, for social posts"), (AspectRatio.Tall, "9:16", "Tall, for phones and Shorts"), (AspectRatio.Portrait, "4:5", "Portrait, for social feeds")];
            for (var o = 0; o < options.Length; o++)
            {
                shapes.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
                var (a, name, tip) = options[o];
                var b = new Button { Classes = { "tab" }, Content = name, FontSize = 12, Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Stretch };
                b.Classes.Set("on", f.Aspect == a); ToolTip.SetTip(b, tip);
                b.Click += (_, _) => SetFrame(x => x with { Aspect = a }, "aspect", true);
                Grid.SetColumn(b, o); shapes.Children.Add(b);
            }
            items.Add(new Border { Classes = { "track" }, Child = shapes });
        }
        if (p.PointerRedrawn)
        {
            // The pointer was left out of the picture, so how it looks can still change.
            var ps = p.Pointer;
            void Set(Func<PointerStyle, PointerStyle> change, string key) { _fromInspector = true; try { _edit.Apply(_edit.Current with { Pointer = change(_edit.Current.Pointer) }, "pointer-" + key); } finally { _fromInspector = false; } }
            items.Add(Caption("Pointer"));
            items.Add(Pair("Show the pointer", Switch("Show the pointer", ps.Show, v => { Set(x => x with { Show = v }, "show"); ShowInspector(); })));
            if (ps.Show)
            {
                items.Add(Amount("Size", ps.Size * 100, 50, 300, v => $"{v:0}%", v => Set(x => x with { Size = Math.Round(v / 5) * 5 / 100 }, "size")));
                items.Add(Pair("Smooth movement", Switch("Smooth movement", ps.Smooth, v => Set(x => x with { Smooth = v }, "smooth"))));
                items.Add(Pair("Hide when still", Switch("Hide when still", ps.HideWhenStill, v => Set(x => x with { HideWhenStill = v }, "still"))));
                items.Add(Pair("Dip on each click", Switch("Dip on each click", ps.PressEffect, v => Set(x => x with { PressEffect = v }, "press"))));
                items.Add(Tiles([(PointerLook.Dark, "Dark", (Control)Ui.Icon(Icons.Select, 18)), (PointerLook.Light, "Light", Ui.Icon(Icons.Select, 18, Brushes.White)),
                    (PointerLook.Dot, "Dot", new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Background = new SolidColorBrush(Color.Parse("#73FFD84D")), BorderBrush = AppTheme.Text2, BorderThickness = new Thickness(1) })],
                    ps.Look, v => { Set(x => x with { Look = v }, "look"); ShowInspector(); }));
            }
        }
        if (p.Camera is { } cam)
        {
            // The webcam: recorded separately, so its bubble can still change. Drag it on the picture to move it.
            void SetCam(Func<CameraStyle, CameraStyle> change, string key) { _fromInspector = true; try { _edit.Apply(_edit.Current with { Camera = change(_edit.Current.Camera!) }, "camera-" + key); } finally { _fromInspector = false; } }
            items.Add(Caption("Camera"));
            items.Add(Pair("Show the camera", Switch("Show the camera", cam.Show, v => { SetCam(x => x with { Show = v }, "show"); ShowInspector(); })));
            if (cam.Show)
            {
                Control Choose<T>(string label, (T Value, string Text)[] options, T current, Action<T> pick) where T : notnull
                {
                    var g = new Grid { ColumnSpacing = 3 };
                    for (var i = 0; i < options.Length; i++)
                    {
                        g.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
                        var (value, text) = options[i];
                        var b = new Button { Classes = { "tab" }, Content = text, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
                        b.Classes.Set("on", Equals(value, current));
                        b.Click += (_, _) => { pick(value); ShowInspector(); };
                        Grid.SetColumn(b, i); g.Children.Add(b);
                    }
                    return Pair(label, new Border { Classes = { "track" }, Child = g, Width = 170 });
                }
                items.Add(Choose("Shape", [(CameraShape.Circle, "Circle"), (CameraShape.Rounded, "Rounded")], cam.Shape, v => SetCam(x => x with { Shape = v }, "shape")));
                items.Add(Choose("Size", [(CameraSize.Small, "S"), (CameraSize.Medium, "M"), (CameraSize.Large, "L")], cam.Size, v => SetCam(x => x with { Size = v }, "size")));
                items.Add(Choose("Corner", [(Corner.TopLeft, "↖"), (Corner.TopRight, "↗"), (Corner.BottomLeft, "↙"), (Corner.BottomRight, "↘")], cam.X is null ? cam.Corner : (Corner)(-1),
                    v => SetCam(x => x with { Corner = v, X = null, Y = null }, "corner")));
                var hide = Ui.Button("Hide it from here", () => AddCameraStretch(true)).With(Icons.Hide);
                var large = Ui.Button("Show it large from here", () => AddCameraStretch(false)).With(Icons.Zoom);
                items.Add(new WrapPanel { Children = { hide, large }, ItemSpacing = 6, LineSpacing = 6 });
                items.Add(Ui.Text("Drag the bubble on the picture to move it.", 12, color: Ui.Faint));
            }
        }
        if (p.AudioTracks.Count > 0) items.Add(Caption("Audio"));
        for (var n = 0; n < p.AudioTracks.Count; n++)
        {
            var (t, k) = (p.AudioTracks[n], n);
            var mute = new Button { Classes = { "ghost", "icon", "small" }, Content = Ui.Icon(t.Muted ? Icons.MicOff : Icons.Speaker, 15, t.Muted ? AppTheme.WarningText : AppTheme.Text2) };
            ToolTip.SetTip(mute, t.Muted ? "Unmute" : "Mute"); Avalonia.Automation.AutomationProperties.SetName(mute, t.Muted ? "Unmute" : "Mute");
            mute.Click += (_, _) => { ChangeTrack(k, x => x with { Muted = !x.Muted }, "mute"); ShowInspector(); };
            var name = new DockPanel { Children = { mute, new TextBlock { Text = t.Kind == AudioKind.System ? "Computer sound" : "Microphone", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center } } };
            DockPanel.SetDock(mute, Dock.Right);
            var card = new StackPanel { Spacing = 8, Children =
            {
                name,
                Amount("Volume", t.Volume * 100, 0, 300, v => t.Muted ? "Muted" : $"{v:0}%", v => ChangeTrack(k, x => x with { Volume = Math.Round(v) / 100 }, "volume")),
                Pair("Noise reduction", Switch("Noise reduction", t.ReduceNoise, v => ChangeTrack(k, x => x with { ReduceNoise = v }, "noise"))),
                Pair("Even out loudness", Switch("Even out loudness", t.Normalize, v => ChangeTrack(k, x => x with { Normalize = v }, "normal"))),
                new Expander { Header = "Sound is early or late", HorizontalAlignment = HorizontalAlignment.Stretch, IsExpanded = t.OffsetMilliseconds != 0,
                    Content = Amount("Move it by", t.OffsetMilliseconds, -500, 500, v => $"{v:+0;-0;0} ms", v => ChangeTrack(k, x => x with { OffsetMilliseconds = (int)v }, "offset")) },
            } };
            card.Opacity = t.Muted ? 0.75 : 1;
            items.Add(new Border { Classes = { "panel" }, Padding = new Thickness(14, 10), Child = card });
        }
    }
    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;

    // ---- saving and exporting ----
    private async Task SaveAsync()
    {
        await _saving;
        if (!_unsaved) return;
        _unsaved = false;
        async Task Write()
        {
            try { await _main.Store.SaveAsync(_edit.Current); _saved.Text = "Saved"; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _unsaved = true; _saved.Text = "Not saved: " + e.Message; }
        }
        await (_saving = Write());
    }
    public async Task CloseAsync()
    {
        if (_closed.IsCancellationRequested) return;
        _autosave.Stop();
        await SaveAsync();
        if (_unsaved) throw new IOException(_saved.Text);
        _closed.Cancel();
        await _player.DisposeAsync();
        _main.Store.DeleteUnusedTakes(_edit.Current);
        if (_edit.CanUndo) try { File.Delete(Path.Combine(_main.Store.FolderOf(_edit.Current.Id), "cover.jpg")); } catch (IOException) { } // the library draws a new one
    }

    private static string FileName(string s) => string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c is ':' or '/' or '\\' ? '-' : c)).Trim();
    private async Task<string?> SavePathAsync(string title, string extension, string kind)
    {
        var file = await TopLevel.GetTopLevel(this)!.StorageProvider.SaveFilePickerAsync(new() { Title = title, SuggestedFileName = FileName(_edit.Current.Title) + "." + extension, DefaultExtension = extension, FileTypeChoices = [new(kind) { Patterns = ["*." + extension] }] });
        if (file is null) return null;
        var path = file.TryGetLocalPath() ?? throw new IOException("Choose a folder on this computer.");
        if (path.EndsWith("." + extension, StringComparison.OrdinalIgnoreCase)) return path;
        path += "." + extension; // the dialog asked about replacing a different name, so ask again for this one
        return !File.Exists(path) || await Dialogs.Confirm(this, "Replace this file?", $"“{Path.GetFileName(path)}” already exists.", "Replace") ? path : null;
    }
    private void Open(string path) => _ = TopLevel.GetTopLevel(this)?.Launcher.LaunchUriAsync(new Uri(path));
    private void Done(string what, string path) => Toast($"{what} {Path.GetFileName(path)}", "Show in folder", () => Open(Path.GetDirectoryName(path)! + Path.DirectorySeparatorChar));
    /// <summary>
    /// The export window, as designed: Video, Step-by-step guide and Screenshots tabs; format tiles; size, quality and
    /// captions; and how long, how big and how quick it will be. Then an "Exported" window to open or show the file.
    /// </summary>
    private async Task ExportAsync()
    {
        if (_exporting is { } running) { ShowExporting(running); return; }
        await _player.PauseAsync();
        var s = _edit.Current.Export; var p = _edit.Current;
        var sizes = new List<(int H, string Name)> { (0, $"Same as recording ({p.Height}p)") };
        if (p.Height < 2160) sizes.Add((2160, "4K"));
        foreach (var h in new[] { 2160, 1440, 1080, 720, 480 }) if (h < p.Height) sizes.Add((h, $"{h}p"));
        string[] qualities = ["Smaller file", "Balanced", "High"];
        var w = new Window { Title = "Export", SizeToContent = SizeToContent.WidthAndHeight, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var length = Timeline.OutputDuration(p);

        // Format tiles.
        var format = s.Format;
        var tiles = new Grid { ColumnDefinitions = new("*,*,*"), ColumnSpacing = 8 };
        var tileButtons = new List<(Button B, ExportFormat F)>();
        foreach (var (f, name, about, col) in new[] { (ExportFormat.Mp4, "MP4", "Plays everywhere", 0), (ExportFormat.WebM, "WebM", "Smaller, for the web", 1), (ExportFormat.Gif, "GIF", "Short clips, no sound", 2) })
        {
            var b = new Button { Classes = { "card" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 10),
                Content = new StackPanel { Spacing = 2, Children = { Ui.Text(name, 15, true), Ui.Text(about, 12, color: Ui.Dim) } } };
            Grid.SetColumn(b, col); tiles.Children.Add(b); tileButtons.Add((b, f));
        }
        var size = Ui.Choice(sizes.Select(x => x.Name), sizes.FirstOrDefault(x => x.H == s.Height, sizes[0]).Name);
        var quality = Ui.Choice(qualities, qualities[(int)s.Quality]);
        // Captions: none, burned in, or a separate .srt file.
        var hasCaptions = Captions.Of(p).Any();
        var captions = p.BurnCaptions ? 1 : s.SubtitleFile ? 2 : 0;
        var captionRow = new Grid { ColumnDefinitions = new("*,*,*"), ColumnSpacing = 3 };
        var captionButtons = new List<Button>();
        foreach (var (text, n) in new[] { ("None", 0), ("Burned in", 1), ("Separate .srt file", 2) })
        {
            var b = new Button { Classes = { "tab" }, Content = text, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
            b.Click += (_, _) => { captions = n; foreach (var o in captionButtons) o.Classes.Set("on", o == b); };
            b.Classes.Set("on", n == captions); Grid.SetColumn(b, n); captionRow.Children.Add(b); captionButtons.Add(b);
        }
        var gpu = Ui.Check("Use the graphics card if possible", s.HardwareEncoding);
        var estimate = new TextBlock { FontSize = 12, Foreground = Ui.Faint, VerticalAlignment = VerticalAlignment.Center };
        void Estimate()
        {
            var h = sizes.First(x => x.Name == (string)size.SelectedItem!).H; if (h == 0) h = p.Height;
            var q = Math.Max(0, quality.SelectedIndex);
            // Rough sizes for screen recordings, which compress well: MB per minute at 1080p.
            var perMinute = format switch { ExportFormat.Gif => 30.0, ExportFormat.WebM => new[] { 3.0, 6.0, 10.0 }[q], _ => new[] { 5.0, 9.0, 14.0 }[q] } * Math.Pow(h / 1080.0, 1.6);
            var mb = Math.Max(1, length.TotalMinutes * perMinute);
            var minutes = Math.Max(0.2, length.TotalMinutes * (h / 1080.0) * (format == ExportFormat.Mp4 && gpu.IsChecked == true ? 0.1 : 0.25));
            estimate.Text = $"{TimeText.Format(length)} long · about {(mb >= 10 ? $"{mb:0}" : $"{mb:0.0}")} MB · about {(minutes < 1 ? $"{Math.Max(10, Math.Round(minutes * 60 / 10) * 10):0} s" : $"{Math.Round(minutes):0} min")}";
        }
        void ShowFormat() { foreach (var (b, f) in tileButtons) b.Classes.Set("on", f == format); captionRow.IsEnabled = format != ExportFormat.Gif; gpu.IsVisible = format == ExportFormat.Mp4; Estimate(); }
        foreach (var (b, f) in tileButtons) b.Click += (_, _) => { format = f; ShowFormat(); };
        size.SelectionChanged += (_, _) => Estimate(); quality.SelectionChanged += (_, _) => Estimate(); gpu.IsCheckedChanged += (_, _) => Estimate();
        ShowFormat();

        var go = false;
        var ok = new Button { Content = "Export…", IsDefault = true }.Primary(); var cancel = new Button { Content = "Cancel", IsCancel = true };
        ok.Click += (_, _) => { go = true; w.Close(); }; cancel.Click += (_, _) => w.Close();
        var videoTab = Dialogs.Spaced(Ui.Labeled("Format", tiles),
            new Grid { ColumnDefinitions = new("*,*"), ColumnSpacing = 12, Children = { Ui.Labeled("Size", size), new Border { Child = Ui.Labeled("Quality", quality), [Grid.ColumnProperty] = 1 } } },
            hasCaptions ? Ui.Labeled("Captions", new Border { Classes = { "track" }, Child = captionRow }) : new Panel(), gpu);
        // The other two tabs lead to what already makes them.
        Func<Task>? other = null;
        var guideTab = Dialogs.Spaced(Ui.Text("A step-by-step guide with a screenshot for each marker or numbered step, as a web page and a Markdown file.", 13, color: Ui.Dim),
            Ui.Button("Make the guide…", () => { other = GuideAsync; w.Close(); return Task.CompletedTask; }).Primary());
        var shotTab = Dialogs.Spaced(Ui.Text($"A picture of the moment at the playhead ({TimeText.Format(_player.Position)}), with everything drawn on it.", 13, color: Ui.Dim),
            Ui.Button("Save a picture…", () => { other = ScreenshotAsync; w.Close(); return Task.CompletedTask; }).Primary());
        var body = new ContentControl { Content = videoTab };
        var tabs = new Grid { ColumnDefinitions = new("*,*,*"), ColumnSpacing = 3 };
        var tabButtons = new List<Button>();
        foreach (var (text, page, col) in new (string, Control, int)[] { ("Video", videoTab, 0), ("Step-by-step guide", guideTab, 1), ("Screenshots", shotTab, 2) })
        {
            var b = new Button { Classes = { "tab" }, Content = text, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
            b.Click += (_, _) => { body.Content = page; foreach (var o in tabButtons) o.Classes.Set("on", o == b); ok.IsVisible = estimate.IsVisible = page == videoTab; };
            b.Classes.Set("on", col == 0); Grid.SetColumn(b, col); tabs.Children.Add(b); tabButtons.Add(b);
        }
        var footer = new DockPanel { Children = { Dialogs.Right(cancel, ok), estimate } };
        DockPanel.SetDock(footer.Children[0], Dock.Right);
        w.Content = new Border { Padding = new Thickness(24), Width = 520, Child = Dialogs.Spaced(Ui.Text("Export", 19, true), new Border { Classes = { "track" }, Child = tabs }, body, footer) };
        await w.ShowDialog(_main);
        if (other is not null) { await other(); return; }
        if (!go) return;

        s = new ExportSettings { Format = format, Quality = (ExportQuality)Math.Max(0, quality.SelectedIndex), Height = sizes.First(x => x.Name == (string)size.SelectedItem!).H, HardwareEncoding = gpu.IsChecked == true, SubtitleFile = hasCaptions && captions == 2 };
        var show = hasCaptions && captions == 1;
        if (s != _edit.Current.Export || show != p.BurnCaptions) _edit.Apply(_edit.Current with { Export = s, BurnCaptions = show });
        p = _edit.Current;
        if (await SavePathAsync("Export video", s.Format switch { ExportFormat.WebM => "webm", ExportFormat.Gif => "gif", _ => "mp4" }, s.Format.ToString()) is not { } path) return;
        if (await RunExportAsync(p, path)) await ExportedAsync(path, p);
    }

    private Window? _exporting;
    private readonly Button _exportPill = new() { IsVisible = false };
    private void ShowExporting(Window w) { _exportPill.IsVisible = false; if (!w.IsVisible) w.Show(_main); w.Activate(); }

    /// <summary>
    /// The export window, as designed: a picture of the video, the bar, the time left, Cancel export and Hide. It doesn't
    /// block the editor: the export works from a copy of the edit taken when it started, so changes made now aren't in it.
    /// Hide leaves "Exporting 64%" in the top bar to bring it back. Returns false if cancelled.
    /// </summary>
    private async Task<bool> RunExportAsync(RecordingProject p, string path)
    {
        using var stop = new CancellationTokenSource();
        var picture = new Image { Stretch = Stretch.UniformToFill };
        var frame = new Border { Height = 140, CornerRadius = new CornerRadius(10), ClipToBounds = true, Background = AppTheme.Border, Child = picture };
        var bar = new ProgressBar { Minimum = 0, Maximum = 1, Height = 8 };
        var done = Ui.Text("Starting…", 13, color: Ui.Dim); var left = Ui.Text("", 13, color: Ui.Dim);
        done.FontFeatures = left.FontFeatures = Ui.Digits;
        var line = new DockPanel { Children = { left, done } }; DockPanel.SetDock(left, Dock.Right);
        var cancel = new Button { Content = "Cancel export" };
        var hide = new Button { Content = "Hide", Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
        var finished = false;
        var w = new Window { Title = "Exporting", SizeToContent = SizeToContent.WidthAndHeight, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
        w.Content = new Border
        {
            Padding = new Thickness(24), Width = 440,
            Child = Dialogs.Spaced(Ui.Text("Exporting…", 19, true), frame, new StackPanel { Spacing = 8, Children = { bar, line } },
                Ui.Text("You can keep editing. Changes made now won’t be in this export.", 13, color: Ui.Faint), Dialogs.Right(cancel, hide)),
        };
        void Hide() { w.Hide(); _exportPill.IsVisible = true; }
        hide.Click += (_, _) => Hide();
        w.Closing += (_, e) => { if (!finished) { e.Cancel = true; Hide(); } };
        cancel.Click += (_, _) => { done.Text = "Cancelling…"; stop.Cancel(); };
        _exportPill.Content = Ui.IconText(Icons.Share, "Exporting…");
        _exportPill.Click -= PillClick; _exportPill.Click += PillClick;
        ToolTip.SetTip(_exportPill, "Show the export");
        _exporting = w;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var progress = new Progress<double>(v =>
        {
            if (stop.IsCancellationRequested) return;
            bar.Value = v;
            done.Text = $"{v * 100:0}%";
            var l = v > 0.03 ? TimeSpan.FromSeconds(clock.Elapsed.TotalSeconds * (1 - v) / v) : (TimeSpan?)null;
            left.Text = l is { } t ? $"About {(t.TotalSeconds < 60 ? $"{Math.Max(1, Math.Ceiling(t.TotalSeconds))} s" : $"{Math.Ceiling(t.TotalMinutes)} min")} left" : "";
            _exportPill.Content = Ui.IconText(Icons.Share, $"Exporting {v * 100:0}%");
        });
        w.Show(_main);
        var at = _player.Position;
        _ = Task.Run(async () =>
        {
            try
            {
                var png = await Exporter.ScreenshotAsync(p, _file, _cursor, at, ct: stop.Token);
                await Dispatcher.UIThread.InvokeAsync(() => picture.Source = new Avalonia.Media.Imaging.Bitmap(new MemoryStream(png)));
            }
            catch (Exception) { }  // the picture is only decoration
        });
        try { await Task.Run(() => Exporter.ExportAsync(p, _file, _cursor, path, progress, stop.Token)); return true; }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { Toast("Export cancelled."); return false; }
        finally { finished = true; _exporting = null; _exportPill.IsVisible = false; w.Close(); }
    }
    private void PillClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) { if (_exporting is { } w) ShowExporting(w); }

    /// <summary>Puts the file itself on the clipboard, so it can be pasted into a folder, a chat or an email.</summary>
    private async Task CopyFileAsync(string path)
    {
        var copied = FileClipboard.Available ? await Task.Run(() => FileClipboard.Copy(path)) : await CopyWithAvaloniaAsync(path);
        if (copied) Toast($"Copied {Path.GetFileName(path)}. Paste it into a folder, chat or email.");
        else throw new IOException("Couldn’t put the file on the clipboard. Use Show in folder and copy it from there.");
    }
    private async Task<bool> CopyWithAvaloniaAsync(string path)
    {
        if ((TopLevel.GetTopLevel(this) ?? _main) is not { Clipboard: { } clipboard } top) return false;
        var item = new DataTransferItem();
        if (await top.StorageProvider.TryGetFileFromPathAsync(path) is { } file) item.SetFile(file);
        item.SetText(path);
        var data = new DataTransfer(); data.Add(item);
        await clipboard.SetDataAsync(data);
        return true;
    }

    /// <summary>The "Exported" window, as designed: the file with a picture, Show in folder, Play, Copy file, Export a guide too, and Done.</summary>
    private async Task ExportedAsync(string path, RecordingProject p)
    {
        var w = new Window { Title = "Exported", SizeToContent = SizeToContent.WidthAndHeight, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var info = new FileInfo(path);
        var height = p.Export.Height == 0 ? p.Height : p.Export.Height;
        var bytes = info.Exists ? info.Length : 0;
        var details = $"{(bytes < 1048576 ? $"{Math.Max(1, bytes / 1024)} KB" : $"{bytes / 1048576.0:0.#} MB")} · {height}p · {TimeText.Format(Timeline.OutputDuration(p))}";
        var picture = new Image { Stretch = Stretch.UniformToFill };
        var name = Ui.Text(Path.GetFileName(path), 14, true); name.TextTrimming = TextTrimming.CharacterEllipsis;
        var file = new Border
        {
            Padding = new Thickness(12), CornerRadius = new CornerRadius(12), Background = AppTheme.Surface1, BorderBrush = AppTheme.Border, BorderThickness = new Thickness(1),
            Child = new DockPanel { Children = { new Border { Width = 96, Height = 54, CornerRadius = new CornerRadius(6), ClipToBounds = true, Background = AppTheme.Border, Margin = new Thickness(0, 0, 12, 0), Child = picture },
                new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center, Children = { name, Ui.Text(details, 13, color: Ui.Dim) } } } },
        };
        DockPanel.SetDock(((DockPanel)file.Child).Children[0], Dock.Left);
        Button Tile(Button b) { b.Height = 48; b.HorizontalAlignment = HorizontalAlignment.Stretch; b.HorizontalContentAlignment = HorizontalAlignment.Center; return b; }
        var folder = Tile(Ui.Button("Show in folder", () => Open(Path.GetDirectoryName(path)! + Path.DirectorySeparatorChar)).With(Icons.Folder)).Primary();
        var play = Tile(Ui.Button("Play", () => Open(path)).With(Icons.Play));
        var copy = Tile(Ui.Button("Copy file", () => CopyFileAsync(path)).With(Icons.Copy));
        var guide = Tile(Ui.Button("Export a guide too", async () => { w.Close(); await GuideAsync(); }).With(Icons.Guide));
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,*"), RowDefinitions = new RowDefinitions("Auto,8,Auto") };
        void Put(Control c, int r, int col) { Grid.SetRow(c, r); Grid.SetColumn(c, col); grid.Children.Add(c); }
        Put(folder, 0, 0); Put(play, 0, 2); Put(copy, 2, 0); Put(guide, 2, 2);
        var close = new Button { Content = "Done", IsDefault = true, IsCancel = true, Background = Brushes.Transparent, BorderThickness = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Right };
        close.Click += (_, _) => w.Close();
        w.Content = new Border
        {
            Padding = new Thickness(24), Width = 440,
            Child = Dialogs.Spaced(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { Ui.Icon(Icons.Check, 22, Ui.Accent), Ui.Text("Exported", 19, true) } }, file, grid, close),
        };
        var at = _player.Position;
        _ = Task.Run(async () =>
        {
            try
            {
                var png = await Exporter.ScreenshotAsync(p, _file, _cursor, at);
                await Dispatcher.UIThread.InvokeAsync(() => picture.Source = new Avalonia.Media.Imaging.Bitmap(new MemoryStream(png)));
            }
            catch (Exception) { }
        });
        await w.ShowDialog(_main);
    }

    /// <summary>The Polish window, as designed: what to fix, how long it takes, and "Polish N things".</summary>
    private async Task<bool> PolishChoices(CheckBox[] offers)
    {
        var w = new Window { Title = "Polish", SizeToContent = SizeToContent.WidthAndHeight, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var ok = new Button { IsDefault = true }.Primary(); var cancel = new Button { Content = "Cancel", IsCancel = true };
        void Count()
        {
            var n = offers.Count(o => o.IsChecked == true);
            ok.Content = n == 0 ? "Polish" : $"Polish {n} thing{(n == 1 ? "" : "s")}"; ok.IsEnabled = n > 0;
        }
        foreach (var o in offers) o.IsCheckedChanged += (_, _) => Count();
        Count();
        ok.Click += (_, _) => w.Close(true); cancel.Click += (_, _) => w.Close(false);
        var footer = new DockPanel { Children = { Dialogs.Right(cancel, ok), new TextBlock { Text = "About a minute · runs on this computer", FontSize = 12, Foreground = Ui.Faint, VerticalAlignment = VerticalAlignment.Center } } };
        DockPanel.SetDock(footer.Children[0], Dock.Right);
        w.Content = new Border
        {
            Padding = new Thickness(24), Width = 470,
            Child = Dialogs.Spaced([Ui.Text("Polish", 19, true), Ui.Text("Pick what to fix. Every change can be undone and tweaked on the timeline.", 13, color: Ui.Dim), .. offers,
                Ui.Text("Your original recording is never changed.", 12, color: Ui.Faint), footer]),
        };
        return await w.ShowDialog<bool>(_main);
    }

    private async Task<bool> Choose(string title, string action, params Control[] content)
    {
        var w = new Window { Title = title, SizeToContent = SizeToContent.WidthAndHeight, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var ok = new Button { Content = action, IsDefault = true }.Primary(); var cancel = new Button { Content = "Cancel", IsCancel = true };
        ok.Click += (_, _) => w.Close(true); cancel.Click += (_, _) => w.Close(false);
        w.Content = new Border { Padding = new Thickness(24), Width = 430, Child = Dialogs.Spaced([Ui.Text(title, 19, true), .. content, Dialogs.Right(cancel, ok)]) };
        return await w.ShowDialog<bool>(_main);
    }
    private async Task ScreenshotAsync()
    {
        var (p, t) = (_edit.Current, _player.Position);
        if (await SavePathAsync("Save picture", "png", "PNG picture") is not { } path) return;
        await File.WriteAllBytesAsync(path, await Exporter.ScreenshotAsync(p, _file, _cursor, t));
        Done("Saved", path);
    }
    private async Task PackageAsync()
    {
        if (await SavePathAsync("Save project file", "showflow", "Showflow project") is not { } path) return;
        Toast("Saving…");
        await _main.Store.ExportPackageAsync(_edit.Current, path);
        Done("Saved", path);
    }
    private async Task GuideAsync()
    {
        var p = _edit.Current;
        if (!p.Events.Any(e => e is MarkerEvent or AnnotationEvent { Shape: AnnotationShape.Step })) throw new InvalidOperationException("Add markers or numbered steps first. Each one becomes a section with a screenshot.");
        var folders = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFolderPickerAsync(new() { Title = "Choose a folder for the guide" });
        if (folders.Count == 0) return;
        var root = folders[0].TryGetLocalPath() ?? throw new IOException("Choose a folder on this computer.");
        var folder = Path.Combine(root, FileName(p.Title) + " guide");
        if (Directory.Exists(folder) && !await Dialogs.Confirm(this, "Replace the guide?", "There is already a guide for this recording there. Any changes you made to it will be lost.", "Replace")) return;
        await Dialogs.Progress(this, "Making the guide", (progress, ct) => GuideWriter.WriteAsync(p, _file, _cursor, folder, progress, ct));
        Toast("The guide is ready.", "Open it", () => Open(Path.Combine(folder, "guide.html")));
    }
}
