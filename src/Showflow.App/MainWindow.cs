using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Showflow.Core;
using Showflow.Media.Capture;
using Showflow.Storage;

namespace Showflow.App;

/// <summary>SHOWFLOW_TRACE=1 prints timings, for finding slow steps.</summary>
internal static class Trace
{
    private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
    private static readonly bool On = Environment.GetEnvironmentVariable("SHOWFLOW_TRACE") == "1";
    public static void Mark(string what) { if (On) Console.Error.WriteLine($"{Clock.ElapsedMilliseconds,7} ms  {what}"); }
}

public sealed class MainWindow : Window
{
    public static MainWindow? Instance { get; private set; }
    public LocalProjectStore Store { get; } = new(Environment.GetEnvironmentVariable("SHOWFLOW_PROJECTS"));
    internal Recorder Recorder { get; }
    private readonly ContentControl _page = new() { Classes = { "page" } };
    private readonly Panel _toasts = new() { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, Margin = new Thickness(0, 9, 0, 0) };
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
        _home = new HomeView(this);
        Content = new Panel { Children = { _page, _toasts } };
        Show(_home);
        Opened += async (_, _) =>
        {
            foreach (var (p, error) in await Recorder.RecoverAsync(Store))
                Toast(error is null ? $"Recovered “{p.Title}”, which was cut off last time." : $"“{p.Title}” could not be recovered: {error}");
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

    private void Show(Control page)
    {
        _page.Opacity = 0; _page.Content = page;
        Dispatcher.UIThread.Post(() => _page.Opacity = 1, DispatcherPriority.Loaded);
    }

    /// <summary>A short message that goes away by itself, with one optional thing to do about it.</summary>
    public async void Toast(string text, string? action = null, Action? act = null)
    {
        var row = Ui.Row(Ui.Text(text, 14, color: Ui.OnAccent)); row.Spacing = 10;
        var toast = new Border { Classes = { "toast" }, Child = row, Opacity = 0, RenderTransform = Avalonia.Media.Transformation.TransformOperations.Parse("translateY(-14px)"), MaxWidth = 560 };
        if (action is null) toast.Padding = new Thickness(16, 11);
        else row.Children.Add(Ui.Button(action, () => { act?.Invoke(); _toasts.Children.Remove(toast); }));
        _toasts.Children.Clear(); _toasts.Children.Add(toast);
        await Task.Delay(20);
        toast.Opacity = 1; toast.RenderTransform = Avalonia.Media.Transformation.TransformOperations.Parse("translateY(0px)");
        await Task.Delay(TimeSpan.FromSeconds(action is null ? 3.5 : 7));
        toast.Opacity = 0;
        await Task.Delay(200);
        _toasts.Children.Remove(toast);
    }

    public async Task OpenProjectAsync(RecordingProject p)
    {
        if (p.Width == 0 || p.Duration == TimeSpan.Zero) // projects from before version 2, and new imports
        {
            p = await Recorder.DescribeRecordingAsync(p, Store.MediaPath(p) ?? throw new FileNotFoundException("This project has no video."));
            await Store.SaveAsync(p);
        }
        _editor = new EditorView(this, p);
        Show(_editor);
        _editor.Focus();
    }
    public async Task GoHomeAsync()
    {
        if (_editor is not null) await _editor.CloseAsync();
        _editor = null;
        Show(_home);
        await _home.RefreshAsync();
    }

    public async Task RecordAsync(RecordingOptions options)
    {
        // The bar appears the moment the source is ready, not once the first second is on disk:
        // it says "Starting" until recording has really begun.
        Recorder.BeforeCapture = async () =>
        {
            if (_bar is not null) return; // resuming after a pause
            Trace.Mark("before capture");
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                WindowState = WindowState.Minimized;
                _bar = new RecorderBar(this);
                _bar.Show(); Trace.Mark("bar shown");
            });
            await Task.Delay(250); // time for the desktop's own animation
        };
        try { await Recorder.StartAsync(options); }
        catch
        {
            _bar?.Finish(); _bar = null;
            WindowState = WindowState.Normal; Activate();
            throw;
        }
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
