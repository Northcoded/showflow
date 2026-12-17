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
    private static readonly string[] Tools = ["Box", "Circle", "Arrow", "Text", "Step", "Spotlight", "Blur", "Pixelate", "Mask", "Zoom"];
    private static readonly string[] Colors = ["#F03E3E", "#F59F00", "#37B24D", "#1C7ED6", "#7048E8", "#FFFFFF", "#111111"];
    private readonly MainWindow _main;
    private readonly EditHistory _edit;
    private readonly string _file;
    private readonly IReadOnlyList<CursorSample>? _cursor;
    private readonly PreviewPlayer _player;
    private readonly VideoView _video;
    private readonly TimelineView _timeline;
    private readonly Dictionary<string, Button> _toolButtons = [];
    private readonly StackPanel _inspector = new() { Spacing = 10 };
    private readonly ScrollViewer _inspectorScroll;
    private readonly TranscriptView _transcript;
    private readonly ContentControl _side = new();
    private readonly Button _details, _words;
    private readonly TextBlock _time = Ui.Text("", 13), _status = Ui.Text("", 12, color: Ui.Dim);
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
        _video = new VideoView(_edit, _cursor);
        _timeline = new TimelineView(_edit);
        _play = Ui.Button("Play", TogglePlay, "Space"); _play.MinWidth = 70;
        _undo = Ui.Button("Undo", _edit.Undo, "Ctrl+Z"); _redo = Ui.Button("Redo", _edit.Redo, "Ctrl+Y");
        _inspectorScroll = new ScrollViewer { Content = _inspector };
        _transcript = new TranscriptView(_edit);
        _details = Ui.Button("Details", () => ShowSide(false)); _words = Ui.Button("Transcript", () => ShowSide(true), "Read, correct and cut the video by its words");
        _transcript.Go += t => _ = SeekAsync(t);
        _transcript.TranscribeRequested += () => _ = Ui.Guard(_transcript, TranscribeAsync);
        _transcript.RetakeRequested += id => _ = Ui.Guard(_transcript, () => RetakeAsync(id));
        Content = Build(p);
        ShowSide(false);

        _player.FrameReady += f =>
        {
            _latest = f; // if the screen is slower than the video, only the newest frame is drawn
            if (Interlocked.Exchange(ref _frameQueued, 1) == 0) Dispatcher.UIThread.Post(ShowFrame, DispatcherPriority.Render);
        };
        _player.StateChanged += () => Dispatcher.UIThread.Post(() =>
        {
            _video.Playing = _player.IsPlaying; _play.Content = _player.IsPlaying ? "Pause" : "Play";
            if (!_player.IsPlaying) { UpdateTime(); _video.Compose(); if (!_player.HasSound) _status.Text = "No sound device was found, so playback is silent."; }
        });
        _player.Failed += m => Dispatcher.UIThread.Post(() => _status.Text = "Playback problem: " + m);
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
    }

    private Control Build(RecordingProject p)
    {
        var title = Ui.Field(p.Title, s => { if (string.IsNullOrWhiteSpace(s)) return false; _edit.Apply(_edit.Current with { Title = s.Trim() }); return true; });
        title.MinWidth = 260;
        var top = new DockPanel { Margin = new Thickness(12, 10) };
        var right = Ui.Row(Ui.Button("Save picture…", ScreenshotAsync, "Saves the current frame with its markup"), Ui.Button("Make guide…", GuideAsync, "One step with a screenshot for every marker"),
            Ui.Button("Save .showflow…", PackageAsync, "One file with the recording and all edits"), Ui.Button("Export video…", ExportAsync).Primary());
        DockPanel.SetDock(right, Dock.Right);
        top.Children.Add(right); top.Children.Add(Ui.Row(Ui.Button("‹ Recordings", _main.GoHomeAsync), title, _undo, _redo, _status));

        var tools = new WrapPanel { Margin = new Thickness(12, 0, 12, 8) };
        foreach (var t in Tools) { var b = Ui.Button(t, () => ChooseTool(_video.Tool == t ? null : t), "Choose this, then drag on the picture"); b.Margin = new Thickness(0, 0, 6, 0); _toolButtons[t] = b; tools.Children.Add(b); }

        var rate = Ui.Choice(new[] { "0.5×", "1×", "1.5×", "2×" }, "1×", v => _ = _player.SetRateAsync(double.Parse(v.TrimEnd('×'), System.Globalization.CultureInfo.InvariantCulture)));
        var transport = new WrapPanel { Margin = new Thickness(12, 8) };
        foreach (var c in new Control[]
                 {
                     _play, Ui.Button("‹ Frame", () => _player.StepAsync(-1), "Left arrow"), Ui.Button("Frame ›", () => _player.StepAsync(1), "Right arrow"), rate, _time,
                     Ui.Button("Add marker", AddMarker, "M"), Ui.Button("Split", Split, "S"), Ui.Button("Trim start", () => _edit.Apply(Timeline.TrimStart(_edit.Current, _player.Position)), "Cuts everything before the playhead (I)"),
                     Ui.Button("Trim end", () => _edit.Apply(Timeline.TrimEnd(_edit.Current, _player.Position)), "Cuts everything after the playhead (O)"),
                     Ui.Button("Cut silences", CutSilences, "Cuts long pauses in the microphone track; undo brings them back"), Ui.Button("Suggest zooms", SuggestZooms, "Adds zooms around recorded mouse clicks"), Ui.Button("Transcribe…", TranscribeAsync, "Turns speech into captions on this computer"),
                     Ui.Button("−", () => _timeline.Zoom(1 / 1.5), "Shows more of the timeline"), Ui.Button("+", () => _timeline.Zoom(1.5), "Ctrl + mouse wheel")
                 }) { c.Margin = new Thickness(0, 0, 6, 4); transport.Children.Add(c); }

        var side = new Border { Classes = { "panel" }, Width = 300, Margin = new Thickness(0, 0, 12, 0), Padding = new Thickness(16), Child = SidePanel() };
        var middle = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 12, Margin = new Thickness(12, 0, 0, 0) };
        Grid.SetColumn(side, 1); middle.Children.Add(_video); middle.Children.Add(side);
        var grid = new Grid { RowDefinitions = new("Auto,Auto,3*,Auto,Auto,1.3*") };
        var splitter = new GridSplitter { Height = 5, Background = Ui.Panel, ResizeDirection = GridResizeDirection.Rows };
        Control[] rows = [top, tools, middle, transport, splitter, new ScrollViewer { Content = _timeline }];
        for (var i = 0; i < rows.Length; i++) { Grid.SetRow(rows[i], i); grid.Children.Add(rows[i]); }
        return grid;
    }

    private Control SidePanel()
    {
        var tabs = Ui.Row(_details, _words); tabs.Margin = new Thickness(0, 0, 0, 12);
        DockPanel.SetDock(tabs, Dock.Top);
        return new DockPanel { Children = { tabs, _side } };
    }
    private void ShowSide(bool transcript)
    {
        _side.Content = transcript ? _transcript : _inspectorScroll;
        foreach (var (b, on) in new[] { (_details, !transcript), (_words, transcript) }) { b.Opacity = on ? 1 : 0.55; b.FontWeight = on ? FontWeight.SemiBold : FontWeight.Normal; }
        if (transcript) _transcript.Refresh();
    }

    private async Task TranscribeAsync()
    {
        await _player.PauseAsync();
        var p = _edit.Current;
        if (p.AudioTracks.Count == 0) throw new InvalidOperationException("This recording has no sound to transcribe.");
        var models = Transcriber.Models; var ready = SpeechPanel.Preferred(); var settings = AppSettings.Current;
        var model = Ui.Choice(models, ready);
        var language = Ui.Choice(Transcriber.Languages.Select(l => l.Name), Transcriber.Languages.FirstOrDefault(l => l.Code == settings.Language, Transcriber.Languages[0]).Name);
        var track = Ui.Choice(p.AudioTracks.Select(t => t.Name), (p.AudioTracks.FirstOrDefault(t => t.Kind == AudioKind.Microphone) ?? p.AudioTracks[0]).Name);
        if (!await Choose("Transcribe speech", "Transcribe", Ui.Labeled("Listen to", track), Ui.Labeled("Language", language), Ui.Labeled("Model", model),
                Ui.Button("Word list…", () => WordListDialog.ShowAsync(this), "Names and terms that should be spelled right"),
                Ui.Text("This happens on your computer; the recording is never uploaded. The model is downloaded once from huggingface.co and then works offline." +
                    (Captions.Of(p).Any() ? " The current captions will be replaced; undo brings them back." : ""), 12, color: Ui.Dim))) return;
        var chosen = (SpeechModel)model.SelectedItem!; var stream = p.AudioTracks[Math.Max(0, track.SelectedIndex)].StreamIndex;
        var code = Transcriber.Languages[Math.Max(0, language.SelectedIndex)].Code;
        AppSettings.Change(s => s with { Language = code });
        if (!chosen.IsHere) await Dialogs.Progress(this, "Downloading the speech model", (progress, ct) => Transcriber.DownloadAsync(chosen, progress, ct));
        List<CaptionEvent> found = [];
        await Dialogs.Progress(this, "Transcribing", async (progress, ct) => found = await Transcriber.TranscribeAsync(_file, stream, chosen, code, new WordList(AppSettings.Current.Words, p.Client), progress, ct));
        if (found.Count == 0) throw new InvalidOperationException("No speech was found in that track.");
        _edit.Apply(_edit.Current with { Events = [.. _edit.Current.Events.Where(e => e is not CaptionEvent), .. KeepRetakenWords(_edit.Current, found)] });
        _status.Text = $"{found.Count} captions";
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
        _status.Text = "The new take is in. Undo brings the original back.";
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
                if (t.Kind == AudioKind.Microphone && peaks.Length > 50 && peaks.Max() < 0.003) _status.Text = "The microphone track is silent. Check which microphone is selected.";
            }
            _timeline.SetThumbnails(await Task.Run(() => MediaAnalysis.ThumbnailsAsync(_edit.Current, _file, 16, ct: _closed.Token)));
        }
        catch (OperationCanceledException) { }
        catch (MediaException e) { _status.Text = e.Message; }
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
        _time.Text = $"{TimeText.Format(_player.Position)} / {TimeText.Format(_edit.Current.Duration)}   finished: {TimeText.Format(Timeline.OutputDuration(_edit.Current))}";
    }
    private async Task TogglePlay() { if (_player.IsPlaying) { await _player.PauseAsync(); _player.ShowCurrent(); } else { ChooseTool(null); _player.Play(); } }
    private async Task SeekAsync(TimeSpan t) { await _player.SeekAsync(t); UpdateTime(); }

    // ---- editing ----
    private void OnEdited()
    {
        _unsaved = true; _autosave.Stop(); _autosave.Start();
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
        foreach (var (t, b) in _toolButtons) if (_video.Tool == t) b.Classes.Add("primary"); else b.Classes.Remove("primary");
    }
    private void ChooseTool(string? tool)
    {
        _video.Tool = tool;
        if (tool is not null) { if (_player.IsPlaying) _ = TogglePlay(); Select(null, null); }
        _video.Cursor = tool is null ? Cursor.Default : new Cursor(StandardCursorType.Cross);
        _video.Compose(); RefreshButtons();
    }
    private void Select(Guid? id, int? clip)
    {
        _video.Selected = _timeline.Selected = id; _timeline.SelectedClip = clip;
        if ((id is not null || clip is not null) && _side.Content == _transcript) ShowSide(false);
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
                Text = shape == AnnotationShape.Text ? "Text" : shape == AnnotationShape.Step ? (_edit.Current.Events.OfType<AnnotationEvent>().Count(n => n.Shape == AnnotationShape.Step) + 1).ToString() : null
            };
        }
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
        _status.Text = n == 0 ? "No long silences found." : $"Cut {n} silence{(n == 1 ? "" : "s")}. Undo brings them back.";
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

    private void ShowInspector()
    {
        var items = _inspector.Children; items.Clear();
        var p = _edit.Current;
        var e = _video.Selected is { } sel ? p.Events.FirstOrDefault(x => x.Id == sel) : null;
        if (e is not null)
        {
            var id = e.Id;
            items.Add(Ui.Text(e switch { AnnotationEvent a => a.Shape == AnnotationShape.Rectangle ? "Box" : a.Shape.ToString(), ZoomEvent => "Zoom", MarkerEvent => "Marker", CaptionEvent => "Caption", VoiceoverEvent => "New take", _ => "Item" }, 17, true));
            if (e is VoiceoverEvent take)
            {
                items.Add(Ui.Text($"{take.TakeLength.TotalSeconds:0.0} s of new speech at {TimeText.Format(take.Start)}." + (take.SlowedPicture ? " The picture is slowed down here to fit it." : ""), 12, color: Ui.Dim));
                items.Add(Ui.Slider("Volume", take.Volume * 100, 0, 400, v => $"{v:0}%", v => Change<VoiceoverEvent>(take.Id, x => x with { Volume = Math.Round(v) / 100 }, "take")));
                items.Add(Ui.Button("Go back to the original voice", DeleteSelected, "Delete key"));
                return;
            }
            items.Add(Ui.Labeled(e is MarkerEvent ? "Time" : "Appears at", Ui.Field(TimeText.Format(e.Start), s =>
            {
                if (!TimeText.TryParse(s, out var t) || t >= p.Duration) return false;
                Change<EditorEvent>(id, x => x is MarkerEvent ? x with { Start = t } : x.End - t is var left && left >= TimeSpan.FromSeconds(0.1) ? x with { Start = t, Duration = left } : x with { Start = t, Duration = Min(x.Duration, p.Duration - t) }, "start"); return true;
            })));
            if (e is not MarkerEvent) items.Add(Ui.Labeled("Disappears at", Ui.Field(TimeText.Format(e.End), s =>
            {
                if (!TimeText.TryParse(s, out var t) || _edit.Current.Events.First(x => x.Id == id).Start + TimeSpan.FromSeconds(0.1) > t) return false;
                Change<EditorEvent>(id, x => x with { Duration = Min(t, p.Duration) - x.Start }, "end"); return true;
            })));
        }
        switch (e)
        {
            case AnnotationEvent a:
                if (a.Shape is AnnotationShape.Text or AnnotationShape.Step)
                {
                    var box = new TextBox { Text = a.Text, AcceptsReturn = a.Shape == AnnotationShape.Text };
                    box.TextChanged += (_, _) => { if (box.Text != a.Text) Change<AnnotationEvent>(a.Id, x => x with { Text = box.Text }, "text"); };
                    items.Add(Ui.Labeled(a.Shape == AnnotationShape.Text ? "Text" : "Number", box));
                }
                if (a.Shape is not (AnnotationShape.Blur or AnnotationShape.Pixelate or AnnotationShape.Spotlight))
                {
                    var swatches = new WrapPanel();
                    foreach (var c in Colors)
                    {
                        var b = new Button { Width = 28, Height = 28, Margin = new Thickness(0, 0, 5, 5), Background = new SolidColorBrush(Color.Parse(c)), BorderBrush = Brushes.White, BorderThickness = new Thickness(a.Color == c ? 2 : 0) };
                        b.Click += (_, _) => { if (a.Shape != AnnotationShape.Mask) _color = c; Change<AnnotationEvent>(a.Id, x => x with { Color = c }, "color"); ShowInspector(); };
                        swatches.Children.Add(b);
                    }
                    items.Add(Ui.Labeled("Colour", swatches));
                }
                if (a.Shape is AnnotationShape.Rectangle or AnnotationShape.Circle or AnnotationShape.Arrow)
                    items.Add(Ui.Slider("Thickness", a.Thickness, 1, 24, v => $"{v:0}", v => Change<AnnotationEvent>(a.Id, x => x with { Thickness = Math.Round(v) }, "thickness")));
                if (!a.IsRedaction) items.Add(Ui.Check("Fade in and out", a.Animate, v => Change<AnnotationEvent>(a.Id, x => x with { Animate = v }, "fade")));
                if (a.Shape is AnnotationShape.Blur or AnnotationShape.Pixelate) items.Add(Ui.Text("For passwords or client data, use Mask: it removes the content completely. Check the whole time range, since a mask does not follow things that move.", 12, color: Ui.Dim));
                break;
            case ZoomEvent z:
                items.Add(Ui.Slider("Strength", z.Scale, 1.05, 6, v => $"{v:0.0}×", v => Change<ZoomEvent>(z.Id, x => x with { Scale = v, Automatic = false }, "scale")));
                items.Add(Ui.Slider("Movement", z.EaseSeconds, 0.1, 2, v => $"{v:0.0} s", v => Change<ZoomEvent>(z.Id, x => x with { EaseSeconds = v, Automatic = false }, "ease")));
                if (_cursor is { Count: > 0 }) items.Add(Ui.Check("Follow the pointer", z.FollowCursor, v => Change<ZoomEvent>(z.Id, x => x with { FollowCursor = v, Automatic = false }, "follow")));
                items.Add(Ui.Text("Drag the outlined area on the picture to move it, or its corners to resize it.", 12, color: Ui.Dim));
                break;
            case MarkerEvent m:
                var label = new TextBox { Text = m.Label }; label.TextChanged += (_, _) => { if (label.Text != m.Label) Change<MarkerEvent>(m.Id, x => x with { Label = label.Text ?? "" }, "label"); };
                var notes = new TextBox { Text = m.Notes, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 90 }; notes.TextChanged += (_, _) => { if ((notes.Text ?? "") != (m.Notes ?? "")) Change<MarkerEvent>(m.Id, x => x with { Notes = notes.Text }, "notes"); };
                items.Add(Ui.Labeled("Chapter title", label)); items.Add(Ui.Labeled("Instructions for the guide", notes));
                if (Captions.SaidAt(p, m) is { Length: > 0 } said) items.Add(Ui.Button("Use what was said", () => { Change<MarkerEvent>(m.Id, x => x with { Notes = said }, "said"); ShowInspector(); }, said));
                break;
            case CaptionEvent c:
                var words = new TextBox { Text = c.Text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 80 }; words.TextChanged += (_, _) => { if (words.Text != c.Text) Change<CaptionEvent>(c.Id, x => x with { Text = words.Text ?? "" }, "caption"); };
                items.Add(Ui.Labeled("Words", words));
                items.Add(Ui.Button("Re-record this sentence…", () => RetakeAsync(c.Id), "The new take replaces the original voice"));
                items.Add(Ui.Button("Cut this sentence", () => _edit.Apply(Timeline.RemoveRange(_edit.Current, c.Start, c.End)), "Removes it from the finished video"));
                break;
        }
        if (e is not null) { items.Add(Ui.Button("Delete", DeleteSelected, "Delete key")); return; }

        if (_timeline.SelectedClip is { } i && i < Timeline.ClipsOf(p).Count)
        {
            var clip = Timeline.ClipsOf(p)[i];
            items.Add(Ui.Text(clip.Removed ? "Cut part" : "Part of the video", 17, true));
            items.Add(Ui.Text($"{TimeText.Format(clip.Start)} to {TimeText.Format(clip.End)}", 12, color: Ui.Dim));
            items.Add(Ui.Labeled("Speed", Ui.Choice(new[] { 0.5, 1, 1.25, 1.5, 2, 4, 8 }, clip.Speed, v => _edit.Apply(Timeline.Update(_edit.Current, i, c => c with { Speed = v })))));
            items.Add(Ui.Button(clip.Removed ? "Put back" : "Cut this part", DeleteSelected, "Delete key"));
            return;
        }
        items.Add(Ui.Text("Project", 17, true));
        items.Add(Ui.Labeled("Client", Ui.Field(p.Client ?? "", s => { _fromInspector = true; try { _edit.Apply(_edit.Current with { Client = s.Trim() }); } finally { _fromInspector = false; } return true; })));
        if (p.Events.OfType<ClickEvent>().Any()) items.Add(Ui.Check("Show mouse clicks", p.ShowClicks, v => _edit.Apply(_edit.Current with { ShowClicks = v })));
        if (Captions.Of(p).Any()) items.Add(Ui.Check("Show captions in the video", p.BurnCaptions, v => _edit.Apply(_edit.Current with { BurnCaptions = v })));
        for (var n = 0; n < p.AudioTracks.Count; n++)
        {
            var (t, k) = (p.AudioTracks[n], n);
            items.Add(Ui.Text(t.Name, 14, true));
            items.Add(Ui.Slider("Volume", t.Volume * 100, 0, 300, v => $"{v:0}%", v => ChangeTrack(k, x => x with { Volume = Math.Round(v) / 100 }, "volume")));
            items.Add(Ui.Check("Mute", t.Muted, v => ChangeTrack(k, x => x with { Muted = v }, "mute")));
            items.Add(Ui.Check("Reduce background noise", t.ReduceNoise, v => ChangeTrack(k, x => x with { ReduceNoise = v }, "noise")));
            items.Add(Ui.Check("Even out loudness", t.Normalize, v => ChangeTrack(k, x => x with { Normalize = v }, "normal")));
            items.Add(Ui.Slider("Shift sound", t.OffsetMilliseconds, -500, 500, v => $"{v:+0;-0;0} ms", v => ChangeTrack(k, x => x with { OffsetMilliseconds = (int)v }, "offset")));
        }
        items.Add(Ui.Text("Choose a tool above and drag on the picture to mark something. Click anything on the timeline to change it.", 12, color: Ui.Dim));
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
            try { await _main.Store.SaveAsync(_edit.Current); _status.Text = "Saved"; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _unsaved = true; _status.Text = "Could not save: " + e.Message; }
        }
        await (_saving = Write());
    }
    public async Task CloseAsync()
    {
        if (_closed.IsCancellationRequested) return;
        _autosave.Stop();
        await SaveAsync();
        if (_unsaved) throw new IOException(_status.Text);
        _closed.Cancel();
        await _player.DisposeAsync();
        _main.Store.DeleteUnusedTakes(_edit.Current);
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
    private async Task ExportAsync()
    {
        await _player.PauseAsync();
        var s = _edit.Current.Export; var p = _edit.Current;
        var sizes = new List<(int H, string Name)> { (0, $"Same as the recording ({p.Width}×{p.Height})") };
        foreach (var h in new[] { 2160, 1440, 1080, 720, 480 }) if (h < p.Height) sizes.Add((h, $"{h}p"));
        var format = Ui.Choice(Enum.GetValues<ExportFormat>(), s.Format); var quality = Ui.Choice(Enum.GetValues<ExportQuality>(), s.Quality);
        var size = Ui.Choice(sizes.Select(x => x.Name), sizes.FirstOrDefault(x => x.H == s.Height, sizes[0]).Name);
        var gpu = Ui.Check("Use the graphics card if it can (MP4 only)", s.HardwareEncoding);
        var burn = Ui.Check("Show captions in the video", p.BurnCaptions); var srt = Ui.Check("Also save a subtitle file (.srt)", s.SubtitleFile);
        burn.IsVisible = srt.IsVisible = Captions.Of(p).Any();
        if (!await Choose("Export video", "Choose where to save…", Ui.Labeled("Format", format), Ui.Labeled("Size", size), Ui.Labeled("Quality", quality), gpu, burn, srt,
                Ui.Text($"Finished length: {TimeText.Format(Timeline.OutputDuration(p))}. Chapters go into MP4 and WebM files.", 12, color: Ui.Dim))) return;
        s = new ExportSettings { Format = (ExportFormat)format.SelectedItem!, Quality = (ExportQuality)quality.SelectedItem!, Height = sizes.First(x => x.Name == (string)size.SelectedItem!).H, HardwareEncoding = gpu.IsChecked == true, SubtitleFile = srt.IsChecked == true };
        var show = burn.IsChecked == true;
        if (s != _edit.Current.Export || show != p.BurnCaptions) _edit.Apply(_edit.Current with { Export = s, BurnCaptions = show });
        p = _edit.Current;
        if (await SavePathAsync("Export video", s.Format switch { ExportFormat.WebM => "webm", ExportFormat.Gif => "gif", _ => "mp4" }, s.Format.ToString()) is not { } path) return;
        await Dialogs.Progress(this, "Exporting video", (progress, ct) => Exporter.ExportAsync(p, _file, _cursor, path, progress, ct));
        _status.Text = "Exported " + Path.GetFileName(path);
    }
    private async Task<bool> Choose(string title, string action, params Control[] content)
    {
        var w = new Window { Title = title, SizeToContent = SizeToContent.WidthAndHeight, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var ok = new Button { Content = action, IsDefault = true }.Primary(); var cancel = new Button { Content = "Cancel", IsCancel = true };
        ok.Click += (_, _) => w.Close(true); cancel.Click += (_, _) => w.Close(false);
        w.Content = new Border { Padding = new Thickness(24), Width = 400, Child = Ui.Column([Ui.Text(title, 18, true), .. content, Ui.Row(ok, cancel)]) };
        return await w.ShowDialog<bool>(_main);
    }
    private async Task ScreenshotAsync()
    {
        var (p, t) = (_edit.Current, _player.Position);
        if (await SavePathAsync("Save picture", "png", "PNG picture") is not { } path) return;
        await File.WriteAllBytesAsync(path, await Exporter.ScreenshotAsync(p, _file, _cursor, t));
        _status.Text = "Saved " + Path.GetFileName(path);
    }
    private async Task PackageAsync()
    {
        if (await SavePathAsync("Save project file", "showflow", "Showflow project") is not { } path) return;
        _status.Text = "Saving…";
        await _main.Store.ExportPackageAsync(_edit.Current, path);
        _status.Text = "Saved " + Path.GetFileName(path);
    }
    private async Task GuideAsync()
    {
        var p = _edit.Current;
        if (!p.Events.OfType<MarkerEvent>().Any()) throw new InvalidOperationException("Add markers first. Each one becomes a step with a screenshot.");
        var folders = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFolderPickerAsync(new() { Title = "Choose a folder for the guide" });
        if (folders.Count == 0) return;
        var root = folders[0].TryGetLocalPath() ?? throw new IOException("Choose a folder on this computer.");
        var folder = Path.Combine(root, FileName(p.Title) + " guide");
        if (Directory.Exists(folder) && !await Dialogs.Confirm(this, "Replace the guide?", "There is already a guide for this recording there. Any changes you made to it will be lost.", "Replace")) return;
        await Dialogs.Progress(this, "Making the guide", (progress, ct) => GuideWriter.WriteAsync(p, _file, _cursor, folder, progress, ct));
        _status.Text = "Guide saved in " + Path.GetFileName(folder);
    }
}
