using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Showflow.Media.Capture;

namespace Showflow.App;

/// <summary>The small always-on-top controls shown while recording. Drag it anywhere.</summary>
internal sealed class RecorderBar : Window
{
    private bool _done;
    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(nint window, uint affinity);

    public RecorderBar(MainWindow main)
    {
        Title = "Showflow is recording"; Topmost = true; CanResize = false; SizeToContent = SizeToContent.WidthAndHeight; WindowDecorations = Avalonia.Controls.WindowDecorations.None;
        WindowStartupLocation = WindowStartupLocation.Manual;
        if (main.Screens.Primary is { } screen) Position = new PixelPoint(screen.WorkingArea.X + (screen.WorkingArea.Width - (int)(340 * screen.Scaling)) / 2, screen.WorkingArea.Bottom - (int)(90 * screen.Scaling));
        var time = Ui.Text("0:00", 18, true); time.MinWidth = 72; time.FontFeatures = Ui.Digits; time.TextWrapping = TextWrapping.NoWrap;
        var dot = new Avalonia.Controls.Shapes.Ellipse { Width = 12, Height = 12, Fill = Ui.Red, Margin = new Thickness(4, 0, 2, 0) };
        var note = Ui.Text("", 13, color: Ui.Dim); note.TextWrapping = TextWrapping.NoWrap; note.IsVisible = false;
        var r = main.Recorder;
        Button pause = null!;
        pause = Ui.IconButton(Icons.Pause, "Pause. Nothing is recorded until you resume.", async () =>
        {
            if (r.State == RecorderState.Recording) await r.PauseAsync(); else await r.ResumeAsync();
            var paused = r.State == RecorderState.Paused;
            pause.Content = Ui.Icon(paused ? Icons.Play : Icons.Pause, 20); ToolTip.SetTip(pause, paused ? "Resume" : "Pause. Nothing is recorded until you resume.");
            dot.Opacity = paused ? 0.25 : 1;
        }, 20);
        var markers = 0;
        var mark = Ui.IconButton(Icons.Marker, "Mark this moment. Each mark becomes a chapter and a step in the guide.", () => { r.AddMarker(); note.Text = $"{++markers} marked"; note.IsVisible = true; }, 20);
        var stop = Ui.Button("Finish", main.StopRecordingAsync).Primary();
        var row = Ui.Row(dot, time, pause, mark, note, stop); row.Spacing = 8;
        var body = new Border { Background = Ui.Stage, BorderBrush = Ui.Raised, BorderThickness = new Thickness(1), Padding = new Thickness(12, 9), Child = row };
        body.PointerPressed += (_, e) => { if (e.GetCurrentPoint(body).Properties.IsLeftButtonPressed) BeginMoveDrag(e); };
        Content = body;
        var started = false;
        foreach (var b in new Control[] { pause, mark, stop }) b.IsEnabled = false;
        time.Text = "Starting"; time.Foreground = Ui.Dim; dot.Opacity = 0.35;
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Normal, (_, _) =>
        {
            if (!started)
            {
                if (r.State != RecorderState.Recording) return;
                started = true; time.Foreground = Ui.Ink; dot.Opacity = 1;
                foreach (var b in new Control[] { pause, mark, stop }) b.IsEnabled = true;
            }
            time.Text = r.Elapsed.TotalHours >= 1 ? r.Elapsed.ToString(@"h\:mm\:ss") : r.Elapsed.ToString(@"m\:ss");
            if (r.FreeBytes < 3L << 30) { note.Text = $"Only {r.FreeBytes >> 20} MB free"; note.IsVisible = true; }
        });
        timer.Start();
        Opened += (_, _) =>
        {
            // Windows 10 2004 and later can leave this window out of the recording entirely.
            if (OperatingSystem.IsWindows() && TryGetPlatformHandle() is { } h) SetWindowDisplayAffinity(h.Handle, 0x11);
        };
        Closing += async (_, e) =>
        {
            if (_done) { timer.Stop(); return; }
            e.Cancel = true; // closing the bar means "stop and save", never "lose the recording"
            if (r.State is RecorderState.Recording or RecorderState.Paused) await Ui.Guard(stop, main.StopRecordingAsync);
        };
    }
    public void Finish() { _done = true; Close(); }
}
