using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Showflow.Media.Capture;

namespace Showflow.App;

/// <summary>The small always-on-top controls shown while recording.</summary>
internal sealed class RecorderBar : Window
{
    private readonly MainWindow _main;
    private bool _done;
    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(nint window, uint affinity);

    public RecorderBar(MainWindow main)
    {
        _main = main;
        Title = "Showflow is recording"; Topmost = true; CanResize = false; SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        if (main.Screens.Primary is { } screen) Position = new PixelPoint(screen.WorkingArea.Right - (int)(460 * screen.Scaling), screen.WorkingArea.Bottom - (int)(130 * screen.Scaling));
        var time = Ui.Text("0:00.0", 18, true); time.MinWidth = 84;
        var note = Ui.Text("", 12, color: Ui.Dim);
        var r = main.Recorder;
        Button pause = null!;
        pause = Ui.Button("Pause", async () =>
        {
            if (r.State == RecorderState.Recording) await r.PauseAsync(); else await r.ResumeAsync();
            pause.Content = r.State == RecorderState.Paused ? "Resume" : "Pause";
        });
        var markers = 0;
        var mark = Ui.Button("Add marker", () => { r.AddMarker(); note.Text = $"{++markers} marker{(markers == 1 ? "" : "s")}"; });
        var stop = Ui.Button("Stop", main.StopRecordingAsync).Primary();
        Content = new Border { Padding = new Thickness(14, 10), Child = Ui.Row(time, pause, mark, stop, note) };
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Normal, (_, _) =>
        {
            time.Text = Core.TimeText.Format(r.Elapsed);
            if (r.FreeBytes < 3L << 30) note.Text = $"Only {r.FreeBytes >> 20} MB of disk space left";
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
