using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Showflow.Core;
using Showflow.Media.Capture;
using Showflow.Storage;

namespace Showflow.App;

public sealed class MainWindow : Window
{
    public static MainWindow? Instance { get; private set; }
    public LocalProjectStore Store { get; } = new(Environment.GetEnvironmentVariable("SHOWFLOW_PROJECTS"));
    internal Recorder Recorder { get; }
    private readonly HomeView _home;
    private EditorView? _editor;
    private RecorderBar? _bar;
    private bool _closing;

    public MainWindow()
    {
        Instance = this;
        Title = "Showflow"; Width = 1280; Height = 820; MinWidth = 900; MinHeight = 600;
        Recorder = new Recorder(Store);
        Recorder.Interrupted += (project, why) => Dispatcher.UIThread.Post(async () =>
        {
            await ShowAfterRecording(project);
            await Dialogs.Message(this, "Recording ended early", why + (project is null ? "" : "\n\nEverything up to that point was saved."));
        });
        Content = _home = new HomeView(this);
        Opened += async (_, _) =>
        {
            foreach (var (p, error) in await Recorder.RecoverAsync(Store))
                _home.Say(error is null ? $"Recovered “{p.Title}”, which was cut off last time." : $"“{p.Title}” could not be recovered: {error}");
            await _home.RefreshAsync();
        };
        Closing += async (_, e) =>
        {
            if (_closing) return;
            e.Cancel = true; _closing = true; // finish saving first, then really close
            try
            {
                if (Recorder.State is RecorderState.Recording or RecorderState.Paused) await Recorder.StopAsync();
                if (_editor is not null) await _editor.CloseAsync();
            }
            catch (Exception x) { _closing = false; await Dialogs.Message(this, "Showflow could not save", x.Message); return; }
            _bar?.Close();
            Close();
        };
    }

    public async Task OpenProjectAsync(RecordingProject p)
    {
        if (p.Width == 0 || p.Duration == TimeSpan.Zero) // projects from before version 2, and new imports
        {
            p = await Recorder.DescribeRecordingAsync(p, Store.MediaPath(p) ?? throw new FileNotFoundException("This project has no video."));
            await Store.SaveAsync(p);
        }
        _editor = new EditorView(this, p);
        Content = _editor;
        _editor.Focus();
    }
    public async Task GoHomeAsync()
    {
        if (_editor is not null) await _editor.CloseAsync();
        _editor = null;
        Content = _home;
        await _home.RefreshAsync();
    }

    public async Task RecordAsync(RecordingOptions options)
    {
        Recorder.BeforeCapture = async () =>
        {
            if (WindowState == WindowState.Minimized) return; // resuming after a pause
            await Dispatcher.UIThread.InvokeAsync(() => WindowState = WindowState.Minimized);
            await Task.Delay(350); // time for the desktop's own animation
        };
        try { await Recorder.StartAsync(options); }
        catch { WindowState = WindowState.Normal; Activate(); throw; }
        _bar = new RecorderBar(this);
        _bar.Show();
    }
    public async Task StopRecordingAsync() => await ShowAfterRecording(await Recorder.StopAsync());

    private async Task ShowAfterRecording(RecordingProject? p)
    {
        _bar?.Finish(); _bar = null;
        WindowState = WindowState.Normal;
        Activate();
        if (p is not null) await OpenProjectAsync(p); else await _home.RefreshAsync();
    }
}
