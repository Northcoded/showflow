using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Showflow.Core;
using Showflow.Media.Capture;

namespace Showflow.App;

internal sealed class HomeView : UserControl
{
    private static readonly AudioDevice None = new("", "None", false, false);
    private readonly MainWindow _main;
    private readonly ComboBox _source = new(), _mic = new(), _system = new();
    private readonly ComboBox _fps = Ui.Choice(new[] { 30, 60, 15 }, 30);
    private readonly CheckBox _quality = Ui.Check("Higher quality (bigger files, more processor)", false), _cursor = Ui.Check("Show the mouse pointer", true);
    private readonly TextBlock _status = Ui.Text("", 13, color: Ui.Dim);
    private readonly StackPanel _list = new() { Spacing = 8 };

    public HomeView(MainWindow main)
    {
        _main = main;
        foreach (var c in new[] { _source, _mic, _system }) c.MinWidth = 320;
        var record = Ui.Button("Start recording", StartAsync).Primary();
        record.Name = "Record";
        var setup = new Border
        {
            Classes = { "panel" }, Width = 372, VerticalAlignment = VerticalAlignment.Top, Child = Ui.Column(
                Ui.Text("New recording", 20, true),
                Ui.Labeled("Record", _source), Ui.Labeled("Microphone", _mic), Ui.Labeled("Computer sound", _system),
                Ui.Labeled("Frames per second", _fps), _quality, _cursor, Ui.Row(record, Ui.Button("Refresh devices", RefreshDevicesAsync)),
                Ui.Text(CaptureSources.IsWayland
                    ? "Your desktop asks which screen or window to share. Wayland keeps mouse clicks private from other applications, so add zooms by hand or use markers."
                    : "Mouse clicks are noted so that Showflow can suggest zooms. The keyboard is never read.", 12, color: Ui.Dim))
        };
        // Scrolls on small windows, so that the speech models are always reachable.
        var left = new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Content = new StackPanel { Spacing = 14, Width = 372, Children = { setup, new SpeechPanel() } } };
        var library = new DockPanel();
        var top = Ui.Column(Ui.Row(Ui.Text("Recordings", 20, true), Ui.Button("Import a video…", ImportVideoAsync), Ui.Button("Open a .showflow file…", OpenPackageAsync)), _status);
        DockPanel.SetDock(top, Dock.Top);
        library.Children.Add(top);
        library.Children.Add(new ScrollViewer { Content = _list, Margin = new Thickness(0, 12, 0, 0) });
        var grid = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 28, Margin = new Thickness(28) };
        Grid.SetColumn(library, 1);
        grid.Children.Add(left); grid.Children.Add(library);
        Content = grid;
        AttachedToVisualTree += async (_, _) => { if (_source.ItemCount == 0) await RefreshDevicesAsync(); };
    }

    public void Say(string text) => _status.Text = text;

    private async Task RefreshDevicesAsync()
    {
        var sources = await Task.Run(CaptureSources.List);
        _source.ItemsSource = sources; _source.SelectedIndex = sources.Count > 0 ? 0 : -1;
        IReadOnlyList<AudioDevice> audio = [];
        try { audio = await CaptureSources.ListAudioAsync(); } catch (Exception e) { Say("Sound devices could not be listed: " + e.Message); }
        var mics = audio.Where(a => !a.IsSystemAudio).Prepend(None).ToList(); var systems = audio.Where(a => a.IsSystemAudio).Prepend(None).ToList();
        _mic.ItemsSource = mics; _mic.SelectedItem = mics.FirstOrDefault(a => a.IsDefault) ?? mics.ElementAtOrDefault(1) ?? None;
        _system.ItemsSource = systems; _system.SelectedItem = None;
        if (sources.Count == 0) Say("No screen was found to record. You can still import a video.");
    }

    private async Task StartAsync()
    {
        if (_source.SelectedItem is not CaptureSource source) throw new InvalidOperationException("Choose what to record first.");
        Say(source.ChosenByDesktop ? "Choose what to share in your desktop’s window…" : "Starting…");
        try
        {
            await _main.RecordAsync(new RecordingOptions(source)
            {
                Microphone = _mic.SelectedItem is AudioDevice { Id.Length: > 0 } m ? m : null,
                SystemAudio = _system.SelectedItem is AudioDevice { Id.Length: > 0 } s ? s : null,
                FrameRate = _fps.SelectedItem as int? ?? 30, HighQuality = _quality.IsChecked == true, ShowCursor = _cursor.IsChecked == true
            });
        }
        finally { Say(""); }
    }

    public async Task RefreshAsync()
    {
        var projects = await _main.Store.ListAsync();
        _list.Children.Clear();
        foreach (var p in projects)
        {
            var open = Ui.Button("Open", () => _main.OpenProjectAsync(p)).Primary();
            var copy = Ui.Button("Duplicate", async () => { await _main.Store.DuplicateAsync(p); await RefreshAsync(); });
            var delete = Ui.Button("Delete", async () =>
            {
                if (!await Dialogs.Confirm(this, "Delete this recording?", $"“{p.Title}” and its video will be permanently deleted.", "Delete")) return;
                _main.Store.Delete(p.Id); await RefreshAsync();
            });
            var about = $"{p.CreatedAt.LocalDateTime:d MMM yyyy, HH:mm}" + (p.Duration > TimeSpan.Zero ? $" · {TimeText.Format(p.Duration)}" : "") +
                (p.Client is { Length: > 0 } ? $" · {p.Client}" : "") + (p.State == ProjectState.Recording ? " · being recorded or not recoverable" : "");
            var row = new DockPanel();
            var buttons = Ui.Row(open, copy, delete); DockPanel.SetDock(buttons, Dock.Right);
            open.IsEnabled = p.State == ProjectState.Ready;
            row.Children.Add(buttons); row.Children.Add(Ui.Column(Ui.Text(p.Title, 15, true), Ui.Text(about, 12, color: Ui.Dim)));
            _list.Children.Add(new Border { Classes = { "panel" }, Padding = new Thickness(16, 12), Child = row });
        }
        if (projects.Count == 0) _list.Children.Add(Ui.Text("Nothing here yet. Start a recording, or import a video you already have.", color: Ui.Dim));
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
        Say("Copying the video…");
        try
        {
            Directory.CreateDirectory(_main.Store.FolderOf(p.Id));
            await Task.Run(() => File.Copy(path, _main.Store.MediaPath(p)!));
            await _main.Store.SaveAsync(p);
        }
        catch { _main.Store.Delete(p.Id); throw; }
        finally { Say(""); }
        await _main.OpenProjectAsync(p);
    }
    private async Task OpenPackageAsync()
    {
        if (await PickAsync("Open a Showflow project", "Showflow project", "*.showflow") is not { } path) return;
        Say("Opening…");
        try { await _main.OpenProjectAsync(await _main.Store.ImportPackageAsync(path)); } finally { Say(""); }
    }
}
