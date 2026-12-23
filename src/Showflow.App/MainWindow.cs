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
    public LocalProjectStore Store { get; private set; } = new(Environment.GetEnvironmentVariable("SHOWFLOW_PROJECTS") ?? AppSettings.Current.RecordingsFolder);
    /// <summary>On Windows the app draws its own title bar; the system's buttons sit on its right.</summary>
    public static bool OwnTitleBar => OperatingSystem.IsWindows();
    internal Recorder Recorder { get; }
    private readonly ContentControl _page = new() { Classes = { "page" } };
    private readonly Panel _toasts = new() { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Bottom, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 28) };
    private readonly HomeView _home;
    private EditorView? _editor;
    private RecorderBar? _bar;
    private bool _closing;

    public MainWindow()
    {
        Instance = this;
        Title = "Showflow"; Width = 1280; Height = 820; MinWidth = 960; MinHeight = 600;
        if (OwnTitleBar)
        {
            ExtendClientAreaToDecorationsHint = true;
            ExtendClientAreaChromeHints = Avalonia.Platform.ExtendClientAreaChromeHints.PreferSystemChrome;
            ExtendClientAreaTitleBarHeightHint = 40;
        }
        AppTheme.Changed += () => AppTheme.Glass(this, _page.Content is HomeView);
        if (AppSettings.Current.HighContrast) Classes.Add("contrast");
        KeyBindings.Add(new Avalonia.Input.KeyBinding { Gesture = Avalonia.Input.KeyGesture.Parse("Ctrl+OemComma"), Command = new Command(() => SettingsWindow.Open(this)) });
        Recorder = new Recorder(Store);
        Recorder.Interrupted += (project, why) => Dispatcher.UIThread.Post(async () =>
        {
            await ShowAfterRecording(project);
            await Dialogs.Message(this, "Recording ended early", why + (project is null ? "" : "\n\nEverything up to that point was saved."));
        });
        _home = new HomeView(this);
        GlobalShortcut.Start(a => Dispatcher.UIThread.Post(async () => await Ui.Guard(this, () => ShortcutAsync(a))));
        // Ctrl+/ shows the shortcuts anywhere in Showflow, as designed.
        KeyBindings.Add(new Avalonia.Input.KeyBinding { Gesture = Avalonia.Input.KeyGesture.Parse("Ctrl+OemQuestion"), Command = new Command(() => SettingsWindow.Open(this, "Shortcuts")) });
        Content = new Panel { Children = { _page, _toasts } };
        Show(_home);
        Opened += async (_, _) =>
        {
            foreach (var (p, error) in await Recorder.RecoverAsync(Store))
            {
                if (error is not null) { Toast($"“{p.Title}” could not be recovered: {error}"); continue; }
                Avalonia.Media.Imaging.Bitmap? picture = null;
                try
                {
                    if (Store.MediaPath(p) is { } media)
                        picture = new Avalonia.Media.Imaging.Bitmap(new MemoryStream(await Showflow.Media.Exporter.ScreenshotAsync(p, media, null, p.Duration / 2, plain: true)));
                }
                catch (Exception e) when (e is Showflow.Media.MediaException or IOException or ArgumentException) { } // the dialog works without a picture
                switch (await Dialogs.Recovery(this, p, picture))
                {
                    case Dialogs.Recovered.Open: await OpenProjectAsync(p); break;
                    case Dialogs.Recovered.Trash: Store.MoveToTrash(p.Id); Toast($"“{p.Title}” is in the Trash.", "Undo", async () => { Store.Restore(p.Id); await _home.RefreshAsync(); }); break;
                }
            }
            await Store.EmptyOlderThanAsync(AppSettings.Current.TrashDays);
            await _home.RefreshAsync();
            _ = UpdateWindow.CheckQuietlyAsync(this);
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
        AppTheme.Glass(this, page is HomeView); // glass for home; the editor stays solid so the video looks true
        if (OwnTitleBar) ExtendClientAreaTitleBarHeightHint = page is HomeView ? 40 : 52;
        _page.Opacity = 0; _page.Content = page;
        Dispatcher.UIThread.Post(() => _page.Opacity = 1, DispatcherPriority.Loaded);
    }

    /// <summary>
    /// The window's top strip: the app's name and the settings button. On Windows it is the title bar itself
    /// (drag on empty space, double-click to maximise), with room left for the system's buttons.
    /// </summary>
    internal Control TitleBar()
    {
        var mark = new Border { Width = 16, Height = 16, CornerRadius = new CornerRadius(8), BorderBrush = AppTheme.Text, BorderThickness = new Thickness(1.6), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Child = new Avalonia.Controls.Shapes.Ellipse { Width = 6, Height = 6, Fill = AppTheme.Record } };
        var name = new TextBlock { Text = "Showflow", FontSize = 13, FontWeight = Avalonia.Media.FontWeight.SemiBold, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        var settings = Ui.IconButton(Icons.Gear, "Settings  Ctrl+,", () => SettingsWindow.Open(this), 17);
        settings.Classes.Add("small");
        var bar = new DockPanel { Height = 40, Background = Avalonia.Media.Brushes.Transparent, Margin = new Thickness(16, 0, OwnTitleBar ? 140 : 10, 0), Children = { settings, mark, name } };
        DockPanel.SetDock(settings, Dock.Right); DockPanel.SetDock(mark, Dock.Left); DockPanel.SetDock(name, Dock.Left);
        settings.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right;
        return new Border { BorderBrush = AppTheme.Border, BorderThickness = new Thickness(0, 0, 0, 1), Child = bar, IsHitTestVisible = true };
    }

    /// <summary>Recordings moved to another folder: everything is read from there from now on.</summary>
    internal async Task UseFolderAsync(string folder)
    {
        Store = new LocalProjectStore(folder);
        await _home.RefreshAsync();
    }
    internal Task RefreshHomeAsync() => _home.RefreshAsync();
    internal void Repaint() => AppTheme.Glass(this, _page.Content is HomeView);

    /// <summary>A short message that goes away by itself, with one optional thing to do about it.</summary>
    public async void Toast(string text, string? action = null, Action? act = null)
    {
        var row = Ui.Row(Ui.Text(text, 14)); row.Spacing = 12;
        var toast = new Border { Classes = { "toast" }, Child = row, Opacity = 0, RenderTransform = Avalonia.Media.Transformation.TransformOperations.Parse("translateY(14px)"), MaxWidth = 560 };
        if (action is null) toast.Padding = new Thickness(16, 11);
        else row.Children.Add(Ui.Button(action, () => { act?.Invoke(); _toasts.Children.Remove(toast); }).Primary());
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
            var go = await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                WindowState = WindowState.Minimized;
                var outline = RegionOutline.Show(this, options);
                if (!await Countdown.RunAsync(this, options, AppSettings.Current.Countdown)) { outline?.Close(); return false; }
                outline?.CloseAfter(TimeSpan.FromSeconds(2));
                _bar = new RecorderBar(this, options);
                _bar.Show(); Trace.Mark("bar shown");
                return true;
            });
            if (!go) throw new OperationCanceledException("Recording was cancelled during the countdown.");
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
    /// <summary>
    /// A recording shortcut from any app (or "Showflow --toggle-recording" and friends): start as set on home or
    /// finish; pause or resume; or draw a region and record.
    /// </summary>
    private async Task ShortcutAsync(ShortcutAction a)
    {
        switch (a, Recorder.State)
        {
            case (ShortcutAction.Record, RecorderState.Recording or RecorderState.Paused): await StopRecordingAsync(); break;
            case (ShortcutAction.Record, RecorderState.Idle): await _home.StartFromShortcutAsync(); break;
            case (ShortcutAction.Region, RecorderState.Idle): await _home.StartFromShortcutAsync(region: true); break;
            case (ShortcutAction.Pause, RecorderState.Recording): await Recorder.PauseAsync(); break;
            case (ShortcutAction.Pause, RecorderState.Paused): await Recorder.ResumeAsync(); break;
        }
    }

    /// <summary>Stops and puts the recording in the Trash (restorable), from the bar's menu.</summary>
    public async Task DiscardRecordingAsync()
    {
        var p = await Recorder.StopAsync();
        Store.MoveToTrash(p.Id);
        await ShowAfterRecording(null);
        Toast($"“{p.Title}” is in the Trash.", "Undo", async () => { Store.Restore(p.Id); await _home.RefreshAsync(); });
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
