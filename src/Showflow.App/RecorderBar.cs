using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Showflow.Media.Capture;

namespace Showflow.App;

/// <summary>
/// The controls shown while recording, as designed: a pulsing dot and the time, a live microphone level, pause,
/// mark, a red Stop, and a menu to discard or make the bar small. When the microphone is silent for a few seconds the
/// bar turns amber and says so. It starts at the bottom right of the screen being recorded, or just outside the
/// region being recorded, and can be dragged anywhere. On Windows it is left out of the video.
/// </summary>
internal sealed class RecorderBar : Window
{
    private bool _done;
    private readonly MicLevel? _level;
    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(nint window, uint affinity);
    private static readonly IBrush Glass = new SolidColorBrush(Color.FromArgb(235, 14, 14, 16));
    private static readonly IBrush Edge = new SolidColorBrush(Color.FromArgb(31, 255, 255, 255));
    private static readonly IBrush Amber = new SolidColorBrush(Color.FromArgb(128, 245, 166, 35));
    private static readonly IBrush Key = new SolidColorBrush(Color.Parse("#1E1E22"));
    private static readonly IBrush Green = new SolidColorBrush(Color.Parse("#30B356"));
    private static readonly IBrush Off = new SolidColorBrush(Color.Parse("#3A3A40"));
    private static readonly IBrush Accent = new SolidColorBrush(Color.Parse("#E5342A"));
    private static readonly IBrush Warm = new SolidColorBrush(Color.Parse("#F5A623"));

    public RecorderBar(MainWindow main, RecordingOptions options)
    {
        Title = "Showflow is recording"; Topmost = true; CanResize = false; SizeToContent = SizeToContent.WidthAndHeight;
        SystemDecorations = SystemDecorations.None; ShowInTaskbar = false;
        Background = Brushes.Transparent; TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        WindowStartupLocation = WindowStartupLocation.Manual;
        var r = main.Recorder;

        var dot = new Ellipse { Width = 10, Height = 10, Fill = Accent, VerticalAlignment = VerticalAlignment.Center };
        var time = new TextBlock { Text = "Starting", FontSize = 21, FontWeight = FontWeight.SemiBold, FontFeatures = Ui.Digits, Foreground = Ui.Dim, MinWidth = 62, Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };

        // Ten small bars, lit green up to the microphone's level.
        var bars = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Height = 16, Margin = new Thickness(8, 0), VerticalAlignment = VerticalAlignment.Center, IsVisible = options.Microphone is not null };
        int[] heights = [5, 7, 9, 11, 13, 14, 15, 16, 16, 16];
        foreach (var h in heights) bars.Children.Add(new Rectangle { Width = 3, Height = 2, RadiusX = 1, RadiusY = 1, Fill = Off, VerticalAlignment = VerticalAlignment.Bottom });
        var silent = new Button
        {
            IsVisible = false, Height = 36, Padding = new Thickness(12, 0), CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Color.FromArgb(41, 245, 166, 35)), Foreground = new SolidColorBrush(Color.Parse("#FFC56B")), FontSize = 13, FontWeight = FontWeight.SemiBold,
            Content = Ui.IconText(Icons.MicOff, $"{options.Microphone?.Name ?? "The microphone"} is silent · Check input"), VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(silent, "Nothing has been heard for a while. Check the microphone is plugged in, unmuted and the one you meant. The recording carries on.");
        silent.Click += (_, _) => silent.IsVisible = false; // heard: hide until the next silence

        Control Divider() => new Rectangle { Width = 1, Height = 28, Fill = new SolidColorBrush(Color.Parse("#34343A")), Margin = new Thickness(4, 0), VerticalAlignment = VerticalAlignment.Center };
        Button Square(string icon, string tip, Func<Task> act)
        {
            var b = new Button { Width = 44, Height = 44, CornerRadius = new CornerRadius(10), Background = Key, BorderThickness = new Thickness(0), Content = Ui.Icon(icon, 20), HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(b, tip); Avalonia.Automation.AutomationProperties.SetName(b, tip);
            b.Click += async (_, _) => await Ui.Guard(b, act);
            return b;
        }
        Button pause = null!;
        pause = Square(Icons.Pause, "Pause. Nothing is recorded until you resume.", async () =>
        {
            if (r.State == RecorderState.Recording) await r.PauseAsync(); else await r.ResumeAsync();
            var paused = r.State == RecorderState.Paused;
            pause.Content = Ui.Icon(paused ? Icons.Play : Icons.Pause, 20);
            ToolTip.SetTip(pause, paused ? "Resume" : "Pause. Nothing is recorded until you resume.");
            dot.Fill = paused ? Warm : Accent;
        });
        var markers = 0;
        Button mark = null!;
        mark = Square(Icons.Marker, "Mark this moment. Each mark becomes a chapter and a step in the guide.", () =>
        {
            r.AddMarker(); markers++;
            ToolTip.SetTip(mark, $"{markers} marked. Mark this moment again.");
            return Task.CompletedTask;
        });
        var stop = new Button
        {
            Height = 48, Padding = new Thickness(16, 0, 20, 0), CornerRadius = new CornerRadius(11), BorderThickness = new Thickness(0), Background = Accent, Foreground = Brushes.White,
            FontSize = 17, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center,
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { new Rectangle { Width = 14, Height = 14, RadiusX = 3, RadiusY = 3, Fill = Brushes.White, VerticalAlignment = VerticalAlignment.Center }, new TextBlock { Text = "Stop", VerticalAlignment = VerticalAlignment.Center } } },
        };
        ToolTip.SetTip(stop, $"Stop and open the recording ({GlobalShortcut.Keys})");
        stop.Click += async (_, _) => await Ui.Guard(stop, main.StopRecordingAsync);

        // Small: just the dot, the time and Stop.
        var small = false;
        var more = Ui.Menu(new Button { Width = 36, Height = 44, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = new SolidColorBrush(Color.Parse("#B4B4BC")), Content = Ui.Icon(Icons.More, 20) },
            Ui.Item(Icons.Minus, "Make the bar small", () => { small = !small; bars.IsVisible = !small && options.Microphone is not null; pause.IsVisible = mark.IsVisible = !small; }),
            Ui.Item(Icons.Trash, "Discard this recording", async () =>
            {
                if (!await Dialogs.Confirm(this, "Discard this recording?", "It goes to the Trash, where you can restore it.", "Discard", forGood: true)) return;
                await main.DiscardRecordingAsync();
            }));
        ToolTip.SetTip(more, "More: make the bar small, discard");

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { dot, time, bars, silent, Divider(), pause, mark, stop, more } };
        var body = new Border
        {
            Height = 64, Padding = new Thickness(20, 0, 8, 0), CornerRadius = new CornerRadius(14), Background = Glass, BorderBrush = Edge, BorderThickness = new Thickness(1),
            BoxShadow = BoxShadows.Parse("0 20 50 0 #80000000"), Margin = new Thickness(24), Child = row,
        };
        body.PointerPressed += (_, e) => { if (e.GetCurrentPoint(body).Properties.IsLeftButtonPressed && e.Source is not Button) BeginMoveDrag(e); };
        Content = body;

        foreach (var b in new Control[] { pause, mark, stop }) b.IsEnabled = false;
        dot.Opacity = 0.35;
        if (options.Microphone is { } mic)
            try { _level = new MicLevel(mic); }
            catch (Exception e) when (e is not OutOfMemoryException) { bars.IsVisible = false; } // the meter is a help, never a reason not to record
        var started = false; var pulse = 0;
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Normal, (_, _) =>
        {
            if (!started)
            {
                if (r.State != RecorderState.Recording) return;
                started = true; time.Foreground = Ui.Ink; dot.Opacity = 1;
                foreach (var b in new Control[] { pause, mark, stop }) b.IsEnabled = true;
            }
            var e = r.Elapsed;
            // Paused or resumed by the shortcut too: keep the button and dot in step.
            var isPaused = r.State == RecorderState.Paused;
            if (pause.Tag as bool? != isPaused) { pause.Tag = isPaused; pause.Content = Ui.Icon(isPaused ? Icons.Play : Icons.Pause, 20); dot.Fill = isPaused ? Warm : Accent; }
            time.Text = e.TotalHours >= 1 ? e.ToString(@"h\:mm\:ss") : e.ToString(@"mm\:ss");
            if (r.State == RecorderState.Recording && !Motion.Reduced) dot.Opacity = 0.55 + 0.45 * Math.Abs(Math.Cos(++pulse / 9.0));
            if (_level is { } level)
            {
                var lit = (int)Math.Round(level.Current * heights.Length);
                for (var i = 0; i < heights.Length; i++)
                {
                    var bar = (Rectangle)bars.Children[i];
                    bar.Height = r.State == RecorderState.Recording ? heights[i] : 2;
                    bar.Fill = i < lit && r.State == RecorderState.Recording ? Green : Off;
                }
                // Silent for eight seconds while recording: say so, once, until sound comes back.
                var quiet = r.State == RecorderState.Recording && e > TimeSpan.FromSeconds(8) && DateTime.UtcNow - level.LastSound > TimeSpan.FromSeconds(8);
                if (quiet != silent.IsVisible && (quiet || level.Current > MicLevel.Silence)) { silent.IsVisible = quiet; bars.IsVisible = !quiet && !small; body.BorderBrush = quiet ? Amber : Edge; dot.Fill = quiet ? Warm : Accent; }
            }
        });
        timer.Start();
        Opened += (_, _) =>
        {
            // Windows 10 2004 and later can leave this window out of the recording entirely.
            if (OperatingSystem.IsWindows() && TryGetPlatformHandle() is { } h) SetWindowDisplayAffinity(h.Handle, 0x11);
            // Placed once its size is known.
            Dispatcher.UIThread.Post(() => Place(main, options), DispatcherPriority.Loaded);
        };
        Closing += async (_, e) =>
        {
            if (_done) { timer.Stop(); _level?.Dispose(); return; }
            e.Cancel = true; // closing the bar means "stop and save", never "lose the recording"
            if (r.State is RecorderState.Recording or RecorderState.Paused) await Ui.Guard(stop, main.StopRecordingAsync);
        };
    }

    /// <summary>
    /// Bottom right of the screen being recorded, 24 px from the edges. Recording a region, just below it when there's
    /// room (or above), so it stays out of the picture.
    /// </summary>
    private void Place(MainWindow main, RecordingOptions options)
    {
        var s = options.Source;
        var screen = (s.Width > 0 ? main.Screens.All.FirstOrDefault(x => x.Bounds.Contains(new PixelPoint(s.X + 1, s.Y + 1))) : null) ?? main.Screens.ScreenFromWindow(main) ?? main.Screens.Primary;
        if (screen is null) return;
        var measured = Bounds.Width > 1 ? Bounds.Size : DesiredSize;
        var size = new PixelSize((int)(measured.Width * screen.Scaling), (int)(measured.Height * screen.Scaling));
        var work = screen.WorkingArea;
        var at = new PixelPoint(work.Right - size.Width, work.Bottom - size.Height); // the 24 px margin is part of the window
        if (options.Area is { IsWhole: false } a && s.Kind == SourceKind.Monitor)
        {
            var b = screen.Bounds;
            int left = b.X + (int)(a.X * b.Width), top = b.Y + (int)(a.Y * b.Height), bottom = top + (int)(a.Height * b.Height), right = left + (int)(a.Width * b.Width);
            var x = Math.Clamp(right - size.Width + (int)(24 * screen.Scaling), work.X, work.Right - size.Width);
            if (bottom + size.Height - (int)(24 * screen.Scaling) <= work.Bottom) at = new PixelPoint(x, bottom - (int)(24 * screen.Scaling) + (int)(8 * screen.Scaling));
            else if (top - size.Height + (int)(24 * screen.Scaling) >= work.Y) at = new PixelPoint(x, top - size.Height + (int)(16 * screen.Scaling));
        }
        Position = at;
    }

    public void Finish() { _done = true; Close(); }
}

