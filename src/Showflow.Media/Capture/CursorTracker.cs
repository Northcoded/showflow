using Showflow.Core;

namespace Showflow.Media.Capture;

/// <summary>
/// Follows the pointer and mouse buttons while recording, on Windows and X11. Never reads the keyboard.
/// Wayland does not let applications do this, so nothing is collected there.
/// </summary>
internal sealed class CursorTracker(CaptureSource source, Func<TimeSpan?> clock) : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private Thread? _thread;
    public List<CursorSample> Samples { get; } = [];
    public List<ClickEvent> Clicks { get; } = [];
    public static bool Supported => OperatingSystem.IsWindows() || OperatingSystem.IsLinux() && !CaptureSources.IsWayland;

    public void Start()
    {
        if (!Supported) return;
        _thread = new Thread(Run) { IsBackground = true, Name = "Cursor tracking" };
        _thread.Start();
    }

    private void Run()
    {
        var display = OperatingSystem.IsLinux() ? X11.XOpenDisplay(null) : 0;
        if (OperatingSystem.IsLinux() && display == 0) return;
        var held = 0;
        while (!_stop.Token.WaitHandle.WaitOne(16))
        {
            if (Read(display) is not var (px, py, buttons, x, y, w, h) || clock() is not { } t) continue;
            double nx = (px - x) / (double)w, ny = (py - y) / (double)h;
            var inside = nx is >= 0 and <= 1 && ny is >= 0 and <= 1;
            lock (Samples)
            {
                if (inside && (Samples.Count == 0 || Samples[^1].X != nx || Samples[^1].Y != ny)) Samples.Add(new(t.TotalSeconds, nx, ny));
                for (var b = 0; b < 3; b++)
                    if ((buttons & 1 << b) != 0 && (held & 1 << b) == 0 && inside)
                        Clicks.Add(new ClickEvent { Start = t, X = nx, Y = ny, Button = (PointerButton)b });
            }
            held = buttons;
        }
        if (display != 0) X11.XCloseDisplay(display);
    }

    private (int, int, int, int, int, int, int)? Read(nint display)
    {
        int px, py, buttons = 0; var (x, y, w, h) = (source.X, source.Y, source.Width, source.Height);
        if (OperatingSystem.IsWindows())
        {
            if (!Win32.GetCursorPos(out var p)) return null;
            (px, py) = (p.X, p.Y);
            var swapped = Win32.GetSystemMetrics(23) != 0; // left-handed mouse
            if (Win32.GetAsyncKeyState(1) < 0) buttons |= swapped ? 2 : 1;
            if (Win32.GetAsyncKeyState(2) < 0) buttons |= swapped ? 1 : 2;
            if (Win32.GetAsyncKeyState(4) < 0) buttons |= 4;
            if (source.Kind == SourceKind.Window && Win32.Bounds((nint)source.Handle) is { Right: > 0 } r) (x, y, w, h) = (r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        }
        else
        {
            X11.XQueryPointer(display, X11.XDefaultRootWindow(display), out _, out _, out px, out py, out _, out _, out var mask);
            if ((mask & 1 << 8) != 0) buttons |= 1;
            if ((mask & 1 << 10) != 0) buttons |= 2;
            if ((mask & 1 << 9) != 0) buttons |= 4;
        }
        return w > 0 && h > 0 ? (px, py, buttons, x, y, w, h) : null;
    }

    public void Dispose() { _stop.Cancel(); _thread?.Join(1000); }
}
