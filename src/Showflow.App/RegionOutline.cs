using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Showflow.Media.Capture;

namespace Showflow.App;

/// <summary>
/// A red line around the region being recorded, through the countdown and the first two seconds, so you can see what's
/// in the picture. It's four thin windows just outside the region: nothing inside it is covered or blocked, and the
/// recording (which takes only the region) never shows it. A side that touches the edge of the screen has no line.
/// </summary>
internal sealed class RegionOutline
{
    private readonly List<Window> _sides = [];

    public static RegionOutline? Show(MainWindow main, RecordingOptions options)
    {
        var s = options.Source;
        if (options.Area is not { IsWhole: false } a || s.Kind != SourceKind.Monitor) return null;
        var screen = (s.Width > 0 ? main.Screens.All.FirstOrDefault(x => x.Bounds.Contains(new PixelPoint(s.X + 1, s.Y + 1))) : null) ?? main.Screens.Primary;
        if (screen is null) return null;
        var b = screen.Bounds;
        int left = b.X + (int)(a.X * b.Width), top = b.Y + (int)(a.Y * b.Height), right = left + (int)(a.Width * b.Width), bottom = top + (int)(a.Height * b.Height);
        var t = Math.Max(2, (int)Math.Round(3 * screen.Scaling));
        var outline = new RegionOutline();
        void Side(int x, int y, int w, int h)
        {
            // Only where it fits on the screen without reaching into the region.
            if (x < b.X || y < b.Y || x + w > b.Right || y + h > b.Bottom || w <= 0 || h <= 0) return;
            var win = new Window
            {
                SystemDecorations = SystemDecorations.None, Topmost = true, ShowInTaskbar = false, ShowActivated = false, CanResize = false,
                Background = new SolidColorBrush(Color.Parse("#EF4444")), Width = w / screen.Scaling, Height = h / screen.Scaling,
                WindowStartupLocation = WindowStartupLocation.Manual, Position = new PixelPoint(x, y), Title = "Recording area",
                ExtendClientAreaChromeHints = ExtendClientAreaChromeHints.NoChrome,
            };
            outline._sides.Add(win);
            win.Show();
            win.Position = new PixelPoint(x, y); // some desktops move it while showing
        }
        int x0 = Math.Max(b.X, left - t), x1 = Math.Min(b.Right, right + t);
        Side(x0, top - t, x1 - x0, t);       // above
        Side(x0, bottom, x1 - x0, t);        // below
        Side(left - t, top, t, bottom - top); // left
        Side(right, top, t, bottom - top);    // right
        return outline;
    }

    public void Close() { foreach (var w in _sides) w.Close(); _sides.Clear(); }

    /// <summary>Closes it after <paramref name="delay"/>.</summary>
    public async void CloseAfter(TimeSpan delay) { await Task.Delay(delay); Close(); }
}
