using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Showflow.Media.Capture;

public enum SourceKind { Monitor, Window }
/// <param name="Handle">Window handle, monitor handle, or 0 when the desktop asks the user itself.</param>
public sealed record CaptureSource(SourceKind Kind, string Name, long Handle = 0, int X = 0, int Y = 0, int Width = 0, int Height = 0)
{
    public bool ChosenByDesktop => Handle == 0 && Width == 0;
    public override string ToString() => Name;
}
/// <summary>
/// Part of a screen, as fractions of it (0–1), so it means the same whatever the screen's scaling or the size the
/// desktop shares it at. <see cref="In"/> gives it in a picture's pixels, with an even width and height as video needs.
/// </summary>
public sealed record AreaRect(double X, double Y, double Width, double Height)
{
    public (int X, int Y, int Width, int Height) In(int width, int height)
    {
        int x = Math.Clamp((int)Math.Round(X * width), 0, width - 2), y = Math.Clamp((int)Math.Round(Y * height), 0, height - 2);
        int w = Math.Clamp((int)Math.Round(Width * width), 2, width - x) & ~1, h = Math.Clamp((int)Math.Round(Height * height), 2, height - y) & ~1;
        return (x, y, Math.Max(2, w), Math.Max(2, h));
    }

    /// <summary>A point on the whole screen (0–1) as a point in this area (0–1; outside it when beyond 0–1).</summary>
    public (double X, double Y) Inside(double x, double y) => ((x - X) / Width, (y - Y) / Height);

    public bool IsWhole => X <= 0.0005 && Y <= 0.0005 && Width >= 0.999 && Height >= 0.999;
}

public sealed record AudioDevice(string Id, string Name, bool IsDefault, bool IsSystemAudio)
{
    public override string ToString() => Name;
}

public static partial class CaptureSources
{
    public static bool IsWayland => OperatingSystem.IsLinux() &&
        (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) ||
         string.Equals(Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"), "wayland", StringComparison.OrdinalIgnoreCase));

    public static IReadOnlyList<CaptureSource> List()
    {
        if (IsWayland)
            return [new(SourceKind.Monitor, "A screen (your desktop will ask which)"), new(SourceKind.Window, "A window (your desktop will ask which)")];
        if (OperatingSystem.IsWindows()) return Win32.Sources();
        if (OperatingSystem.IsLinux()) return X11.Sources();
        return [];
    }

    public static async Task<IReadOnlyList<AudioDevice>> ListAudioAsync()
    {
        if (OperatingSystem.IsWindows()) return WindowsAudio.Devices();
        return ParsePulse(await FFmpeg.DescribeAsync("-sources", "pulse"));
    }

    public static IReadOnlyList<AudioDevice> ParsePulse(string text)
    {
        var found = new List<AudioDevice>();
        foreach (Match m in PulseRegex().Matches(text))
        {
            var id = m.Groups[2].Value;
            var monitor = id.EndsWith(".monitor", StringComparison.Ordinal);
            var name = m.Groups[3].Value;
            if (monitor && name.StartsWith("Monitor of ", StringComparison.Ordinal)) name = name["Monitor of ".Length..];
            found.Add(new(id, name, m.Groups[1].Value == "*", monitor));
        }
        if (found.Any(d => d.IsSystemAudio)) found.Insert(0, new("@DEFAULT_MONITOR@", "Whatever is playing (default output)", true, true));
        return found;
    }
    [GeneratedRegex(@"^\s*(\*?)\s*(\S+) \[(.*)\]", RegexOptions.Multiline)] private static partial Regex PulseRegex();
}

internal static partial class Win32
{
    [StructLayout(LayoutKind.Sequential)] internal struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] internal struct Point { public int X, Y; }
    private delegate bool MonitorProc(nint monitor, nint dc, ref Rect rect, nint data);
    private delegate bool WindowProc(nint window, nint data);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorProc proc, nint data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowProc proc, nint data);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(nint window, StringBuilder text, int max);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, int attribute, out Rect value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);
    [DllImport("user32.dll")] internal static extern bool GetCursorPos(out Point p);
    [DllImport("user32.dll")] internal static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] internal static extern int GetSystemMetrics(int index);

    internal static Rect Bounds(nint window) => DwmGetWindowAttribute(window, 9, out Rect r, Marshal.SizeOf<Rect>()) == 0 ? r : default;

    // The pointer's shape, for redrawing it.
    [StructLayout(LayoutKind.Sequential)] internal struct CursorInfo { public int Size; public int Flags; public nint Handle; public Point Position; }
    [StructLayout(LayoutKind.Sequential)] internal struct IconInfo { public bool IsIcon; public int HotX; public int HotY; public nint Mask; public nint Color; }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapHeader { public int Type, Width, Height, WidthBytes; public ushort Planes, BitsPixel; public nint Bits; }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapInfoHeader { public int Size, Width, Height; public ushort Planes, BitCount; public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, ClrUsed, ClrImportant; }
    [DllImport("user32.dll")] internal static extern bool GetCursorInfo(ref CursorInfo info);
    [DllImport("user32.dll")] internal static extern nint LoadCursorW(nint instance, nint name);
    [DllImport("user32.dll")] internal static extern bool GetIconInfo(nint icon, out IconInfo info);
    [DllImport("user32.dll")] private static extern bool DrawIconEx(nint dc, int x, int y, nint icon, int width, int height, int step, nint brush, int flags);
    [DllImport("gdi32.dll")] internal static extern bool DeleteObject(nint o);
    [DllImport("gdi32.dll")] private static extern int GetObjectW(nint o, int size, out BitmapHeader header);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint o);
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint dc, ref BitmapInfoHeader info, uint usage, out nint bits, nint section, uint offset);

    internal static (int Width, int Height) BitmapSize(nint bitmap) => GetObjectW(bitmap, Marshal.SizeOf<BitmapHeader>(), out var h) > 0 ? (h.Width, h.Height) : (0, 0);

    /// <summary>Draws a pointer at a size onto a solid background and returns the BGRA pixels, top row first.</summary>
    internal static byte[]? Render(nint cursor, int size, uint background)
    {
        var header = new BitmapInfoHeader { Size = Marshal.SizeOf<BitmapInfoHeader>(), Width = size, Height = -size, Planes = 1, BitCount = 32 };
        var dc = CreateCompatibleDC(0);
        if (dc == 0) return null;
        var dib = CreateDIBSection(dc, ref header, 0, out var bits, 0, 0);
        if (dib == 0) { DeleteDC(dc); return null; }
        try
        {
            var old = SelectObject(dc, dib);
            var fill = new int[size * size]; Array.Fill(fill, unchecked((int)background));
            Marshal.Copy(fill, 0, bits, fill.Length);
            DrawIconEx(dc, 0, 0, cursor, size, size, 0, 0, 3 /* DI_NORMAL */);
            var result = new byte[size * size * 4];
            Marshal.Copy(bits, result, 0, result.Length);
            SelectObject(dc, old);
            return result;
        }
        finally { DeleteObject(dib); DeleteDC(dc); }
    }

    internal static List<CaptureSource> Sources()
    {
        var list = new List<CaptureSource>();
        EnumDisplayMonitors(0, 0, (nint m, nint _, ref Rect r, nint _) =>
        {
            var primary = r is { Left: 0, Top: 0 } ? ", main" : "";
            list.Add(new(SourceKind.Monitor, $"Screen {list.Count + 1} ({r.Right - r.Left}×{r.Bottom - r.Top}{primary})", m, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top));
            return true;
        }, 0);
        var own = (uint)Environment.ProcessId;
        EnumWindows((w, _) =>
        {
            if (!IsWindowVisible(w) || IsIconic(w)) return true;
            GetWindowThreadProcessId(w, out var pid);
            if (pid == own || (DwmGetWindowAttribute(w, 14, out int cloaked, 4) == 0 && cloaked != 0)) return true;
            var title = new StringBuilder(256);
            GetWindowTextW(w, title, 256);
            var r = Bounds(w);
            if (title.Length == 0 || title.ToString() == "Program Manager" || r.Right - r.Left < 64 || r.Bottom - r.Top < 64) return true;
            list.Add(new(SourceKind.Window, title.ToString(), w, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top));
            return true;
        }, 0);
        return list;
    }
}

internal static unsafe partial class X11
{
    private const string Lib = "libX11.so.6";
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public nuint Name; public int Primary, Automatic, OutputCount, X, Y, Width, Height, MmWidth, MmHeight; public nint Outputs; }
    [DllImport(Lib)] internal static extern nint XOpenDisplay(string? name);
    [DllImport(Lib)] internal static extern int XCloseDisplay(nint d);
    [DllImport(Lib)] internal static extern nuint XDefaultRootWindow(nint d);
    [DllImport(Lib)] private static extern nuint XInternAtom(nint d, string name, int onlyIfExists);
    [DllImport(Lib)] private static extern int XGetWindowProperty(nint d, nuint w, nuint property, nint offset, nint length, int delete, nuint type, out nuint actualType, out int format, out nuint count, out nuint after, out nint data);
    [DllImport(Lib)] internal static extern int XFree(nint p);
    [DllImport(Lib)] private static extern int XGetGeometry(nint d, nuint w, out nuint root, out int x, out int y, out uint width, out uint height, out uint border, out uint depth);
    [DllImport(Lib)] private static extern int XTranslateCoordinates(nint d, nuint from, nuint to, int x, int y, out int rx, out int ry, out nuint child);
    [DllImport(Lib)] internal static extern int XQueryPointer(nint d, nuint w, out nuint root, out nuint child, out int rx, out int ry, out int wx, out int wy, out uint mask);
    [DllImport(Lib)] private static extern nint XSetErrorHandler(delegate* unmanaged<nint, nint, int> handler);
    [DllImport("libXrandr.so.2")] private static extern MonitorInfo* XRRGetMonitors(nint d, nuint w, int active, out int count);
    [DllImport("libXrandr.so.2")] private static extern void XRRFreeMonitors(MonitorInfo* m);

    internal static (int X, int Y, int W, int H)? Bounds(nint d, nuint w)
    {
        if (XGetGeometry(d, w, out _, out _, out _, out var width, out var height, out _, out _) == 0) return null;
        XTranslateCoordinates(d, w, XDefaultRootWindow(d), 0, 0, out var x, out var y, out _);
        return (x, y, (int)width, (int)height);
    }

    internal static List<CaptureSource> Sources()
    {
        var list = new List<CaptureSource>();
        var d = XOpenDisplay(null);
        if (d == 0) return list;
        try
        {
            var root = XDefaultRootWindow(d);
            var monitors = XRRGetMonitors(d, root, 1, out var n);
            for (var i = 0; i < n; i++)
            {
                var m = monitors[i];
                list.Add(new(SourceKind.Monitor, $"Screen {i + 1} ({m.Width}×{m.Height}{(m.Primary != 0 ? ", main" : "")})", 0, m.X, m.Y, m.Width, m.Height));
            }
            if (monitors != null) XRRFreeMonitors(monitors);
            if (list.Count == 0 && Bounds(d, root) is { } all) list.Add(new(SourceKind.Monitor, $"Whole desktop ({all.W}×{all.H})", 0, 0, 0, all.W, all.H));

            foreach (var w in Property(d, root, "_NET_CLIENT_LIST", p => (nuint)p))
            {
                var name = Text(d, w, "_NET_WM_NAME") ?? Text(d, w, "WM_NAME");
                var pid = Property(d, w, "_NET_WM_PID", p => (int)p).FirstOrDefault();
                if (string.IsNullOrWhiteSpace(name) || pid == Environment.ProcessId || Bounds(d, w) is not { W: >= 64, H: >= 64 } b) continue;
                list.Add(new(SourceKind.Window, name, (long)w, b.X, b.Y, b.W, b.H));
            }
        }
        finally { XCloseDisplay(d); }
        return list;
    }

    private static List<T> Property<T>(nint d, nuint w, string name, Func<nint, T> read)
    {
        var result = new List<T>();
        if (XGetWindowProperty(d, w, XInternAtom(d, name, 0), 0, 4096, 0, 0, out _, out var format, out var count, out _, out var data) == 0 && data != 0)
        {
            if (format == 32) for (nuint i = 0; i < count; i++) result.Add(read(((nint*)data)[i])); // 32-bit items arrive as C longs
            XFree(data);
        }
        return result;
    }
    private static string? Text(nint d, nuint w, string name)
    {
        string? s = null;
        if (XGetWindowProperty(d, w, XInternAtom(d, name, 0), 0, 1024, 0, 0, out _, out var format, out var count, out _, out var data) == 0 && data != 0)
        {
            if (format == 8 && count > 0) s = Encoding.UTF8.GetString((byte*)data, (int)count);
            XFree(data);
        }
        return s;
    }
}
