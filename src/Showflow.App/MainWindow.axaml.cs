using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Showflow.Core;
using Showflow.Storage;
using System.Diagnostics;

namespace Showflow.App;

public partial class MainWindow : Window
{
    private readonly LocalProjectStore _store = new();
    private IReadOnlyList<RecordingProject> _projects = Array.Empty<RecordingProject>();

    private readonly DesktopRecorder _recorder = new();
    private RecordingProject? _recording;
    private readonly Stopwatch _clock = new();
    private bool _transitioning;

    private async void Record_Click(object? sender, RoutedEventArgs e)
    {
        if (_transitioning) return;
        _transitioning = true;
        RecordButton.IsEnabled = false;
        try
        {
            if (_recorder.Active)
            {
                await _recorder.StopAsync();
                var project = _recording! with { Duration = _clock.Elapsed };
                await _store.SaveAsync(project);
                _recording = null;
                await RefreshProjectsAsync();
                ProjectsList.SelectedIndex = _projects.ToList().FindIndex(p => p.Id == project.Id);
                ProjectsText.Text = "Recording saved.";
            }
            else
            {
                _recording = new RecordingProject { Title = $"Recording {DateTime.Now:yyyy-MM-dd HH:mm:ss}", ScreenRecording = "screen.mp4" };
                var folder = Path.Combine(_store.RootDirectory, _recording.Id.ToString("N"));
                Directory.CreateDirectory(folder);
                await _recorder.StartAsync(Path.Combine(folder, "screen.mp4"));
                _clock.Restart();
                ProjectsText.Text = "Recording desktop — click Stop recording to finish.";
            }
        }
        catch (Exception ex) { ProjectsText.Text = ex.Message; }
        finally
        {
            RecordButton.Content = _recorder.Active ? "Stop recording" : "New recording";
            RecordButton.IsEnabled = true;
            _transitioning = false;
        }
    }

    public MainWindow()
    {
        InitializeComponent();
        Closing += (_, e) => { if (_recorder.Active || _transitioning) { e.Cancel = true; ProjectsText.Text = "Stop recording before closing."; } };
        Opened += async (_, _) => await RefreshProjectsAsync();
    }

    private async void Import_Click(object? sender, RoutedEventArgs e)
    {
        ImportButton.IsEnabled = false;
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Import a screen recording",
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("Video") { Patterns = ["*.mp4", "*.webm", "*.mkv", "*.mov"] }]
            });
            if (files.Count == 0) return;
            var file = files[0];
            var extension = Path.GetExtension(file.Name).ToLowerInvariant();
            if (extension is not (".mp4" or ".webm" or ".mkv" or ".mov"))
                throw new InvalidOperationException("Choose an MP4, WebM, MKV or MOV video.");
            var project = new RecordingProject { Title = Path.GetFileNameWithoutExtension(file.Name), ScreenRecording = "screen" + extension };
            var folder = Path.Combine(_store.RootDirectory, project.Id.ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                await using (var source = await file.OpenReadAsync())
                await using (var target = File.Create(Path.Combine(folder, project.ScreenRecording)))
                    await source.CopyToAsync(target);
                await _store.SaveAsync(project);
            }
            catch
            {
                Directory.Delete(folder, true);
                throw;
            }
            await RefreshProjectsAsync();
            ProjectsList.SelectedIndex = _projects.ToList().FindIndex(p => p.Id == project.Id);
            ProjectsText.Text = "Imported locally. Original video preserved.";
        }
        catch (Exception ex) { ProjectsText.Text = $"Import failed: {ex.Message}"; }
        finally { ImportButton.IsEnabled = true; }
    }

    private void Play_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var index = ProjectsList.SelectedIndex;
            if (index < 0 || index >= _projects.Count) return;
            var project = _projects[index];
            if (project.ScreenRecording is null) throw new InvalidOperationException("This project has no video.");
            var folder = Path.Combine(_store.RootDirectory, project.Id.ToString("N"));
            var path = Path.Combine(folder, Path.GetFileName(project.ScreenRecording));
            if (!File.Exists(path)) throw new FileNotFoundException("Recording not found.");
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) { ProjectsText.Text = $"Playback failed: {ex.Message}"; }
    }

    private async void Marker_Click(object? sender, RoutedEventArgs e)
    {
        MarkerButton.IsEnabled = false;
        try
        {
            var index = ProjectsList.SelectedIndex;
            if (index < 0 || index >= _projects.Count) return;
            if (!TimeSpan.TryParse(MarkerTime.Text, out var time) || time < TimeSpan.Zero)
                throw new InvalidOperationException("Enter a timestamp as HH:MM:SS.");
            var project = _projects[index];
            var label = MarkerLabel.Text?.Trim();
            var updated = project with { Events = [..project.Events, new MarkerEvent { Start = time, Label = string.IsNullOrWhiteSpace(label) ? "Marker" : label }] };
            await _store.SaveAsync(updated);
            await RefreshProjectsAsync();
            ProjectsList.SelectedIndex = _projects.ToList().FindIndex(p => p.Id == project.Id);
            ProjectsText.Text = "Marker saved.";
        }
        catch (Exception ex) { ProjectsText.Text = ex.Message; }
        finally { MarkerButton.IsEnabled = true; }
    }

    private void Selection_Changed(object? sender, SelectionChangedEventArgs e)
    {
        var i = ProjectsList.SelectedIndex;
        MarkersText.Text = i >= 0 && i < _projects.Count
            ? string.Join(Environment.NewLine, _projects[i].Events.OfType<MarkerEvent>().OrderBy(m => m.Start).Select(m => $"{m.Start:c}  {m.Label}"))
            : "";
    }

    private async Task RefreshProjectsAsync()
    {
        _projects = await _store.ListAsync();
        ProjectsList.ItemsSource = _projects.Select(p => p.Title).ToArray();
        ProjectsText.Text = $"{_projects.Count} local projects";
    }
}
