using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Showflow.Media.Capture;

namespace Showflow.App;

/// <summary>
/// The countdown before recording, centred on the screen being recorded, as designed: a big number, what is being
/// recorded, and Cancel (Esc). It closes before the first frame is captured, and on Windows it's left out anyway.
/// </summary>
internal sealed class Countdown : Window
{
    private readonly TaskCompletionSource<bool> _done = new();
    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(nint window, uint affinity);

    private Countdown(string what, int seconds, CancellationToken ct)
    {
        SystemDecorations = SystemDecorations.None; Topmost = true; ShowInTaskbar = false; CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Brushes.Transparent; TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        var number = new TextBlock { Text = seconds.ToString(), FontSize = 96, FontWeight = FontWeight.Bold, Foreground = Brushes.White, FontFeatures = Ui.Digits, HorizontalAlignment = HorizontalAlignment.Center };
        var ring = new Border { Width = 180, Height = 180, CornerRadius = new CornerRadius(90), Background = new SolidColorBrush(Color.FromArgb(235, 14, 14, 16)), BorderBrush = new SolidColorBrush(Color.Parse("#E5342A")), BorderThickness = new Thickness(4), Child = number, HorizontalAlignment = HorizontalAlignment.Center };
        number.VerticalAlignment = VerticalAlignment.Center;
        var cancel = new Button { Content = "Cancel   Esc", Classes = { "secondary", "small" }, HorizontalAlignment = HorizontalAlignment.Center };
        cancel.Click += (_, _) => Finish(false);
        Content = new Border
        {
            Padding = new Thickness(32), Child = new StackPanel
            {
                Spacing = 16,
                Children =
                {
                    ring,
                    new Border { Background = new SolidColorBrush(Color.FromArgb(235, 14, 14, 16)), CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 8), HorizontalAlignment = HorizontalAlignment.Center,
                        Child = new TextBlock { Text = "Recording " + what, Foreground = Brushes.White, FontSize = 14, FontWeight = FontWeight.SemiBold } },
                    cancel,
                },
            },
        };
        Opened += async (_, _) =>
        {
            if (OperatingSystem.IsWindows() && TryGetPlatformHandle() is { } h) SetWindowDisplayAffinity(h.Handle, 0x11);
            Activate(); Focus();
            try
            {
                for (var n = seconds; n > 0; n--) { number.Text = n.ToString(); await Task.Delay(1000, ct); if (_done.Task.IsCompleted) return; }
                Finish(true);
            }
            catch (OperationCanceledException) { Finish(false); }
        };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { Finish(false); e.Handled = true; } };
        Closed += (_, _) => _done.TrySetResult(false);
    }

    private void Finish(bool go) { _done.TrySetResult(go); Close(); }

    /// <summary>Counts down on the screen being recorded. False when cancelled.</summary>
    public static async Task<bool> RunAsync(Window owner, RecordingOptions o, int seconds, CancellationToken ct = default)
    {
        if (seconds <= 0) return true;
        var what = o.Area is { IsWhole: false } ? "a region" : o.Source.Kind == SourceKind.Window ? "a window" : "the screen";
        var w = new Countdown(what, seconds, ct);
        // Centred on the screen being recorded.
        var s = o.Source;
        if (s.Width > 0 && owner.Screens.All.FirstOrDefault(x => x.Bounds.Contains(new PixelPoint(s.X + 1, s.Y + 1))) is { } screen)
        {
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Position = new PixelPoint(screen.Bounds.X + screen.Bounds.Width / 2 - (int)(122 * screen.Scaling), screen.Bounds.Y + screen.Bounds.Height / 2 - (int)(170 * screen.Scaling));
        }
        w.Show();
        return await w._done.Task;
    }
}
