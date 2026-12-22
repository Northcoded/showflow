using System.Runtime.InteropServices;
using Showflow.Core;
using SkiaSharp;

namespace Showflow.Media.Capture;

/// <summary>
/// Follows the pointer and mouse buttons while recording. Never reads the keyboard. On Windows and X11 it asks
/// the system; on Wayland the screen-sharing helper reports the pointer beside the picture (see <see cref="Feed"/>).
/// Besides the position it notes which pointer was showing: the standard ones by name, so they can be redrawn as
/// shapes, and a picture of anything else.
/// </summary>
internal sealed class CursorTracker(CaptureSource source, Func<TimeSpan?> clock, bool shortcuts = false, AreaRect? area = null) : IDisposable
{
    /// <summary>Positions on the whole screen as positions in the recorded area, when only part of it is recorded.</summary>
    private (double X, double Y) InArea(double x, double y) => area is null ? (x, y) : area.Inside(x, y);
    /// <summary>Keyboard shortcuts, only when asked for (see <see cref="Shortcuts"/>).</summary>
    public List<KeyEvent> Keys { get; } = [];
    private readonly ShortcutReader? _shortcuts = shortcuts && ShortcutReader.Supported ? new() : null;
    private readonly CancellationTokenSource _stop = new();
    private Thread? _thread;
    public List<CursorSample> Samples { get; } = [];
    public List<ClickEvent> Clicks { get; } = [];
    public List<(PointerPicture Shape, SKBitmap Bitmap)> Pictures { get; } = [];
    /// <summary>The pointer's height on screen in recording pixels.</summary>
    public double PointerPixels { get; private set; } = OperatingSystem.IsWindows() ? 32 : 24;
    /// <summary>True when the pointer's shape is known, so it can be redrawn instead of recorded in the picture.</summary>
    public static bool CanRedraw => OperatingSystem.IsWindows() || OperatingSystem.IsLinux() && !CaptureSources.IsWayland;
    public static bool Supported => OperatingSystem.IsWindows() || OperatingSystem.IsLinux() && !CaptureSources.IsWayland;
    private readonly Dictionary<string, int> _known = []; // a pointer picture's key -> its shape number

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
        if (OperatingSystem.IsWindows()) PointerPixels = Math.Max(16, Win32.GetSystemMetrics(14 /* SM_CYCURSOR */));
        else if (int.TryParse(Environment.GetEnvironmentVariable("XCURSOR_SIZE"), out var size) && size > 8) PointerPixels = size;
        var held = 0;
        while (!_stop.Token.WaitHandle.WaitOne(8))
        {
            if (_shortcuts?.Read(display) is { } combo && clock() is { } kt)
                lock (Samples) Keys.Add(new KeyEvent { Start = kt, Keys = combo });
            if (Read(display) is not var (px, py, buttons, x, y, w, h) || clock() is not { } t) continue;
            var (nx, ny) = InArea((px - x) / (double)w, (py - y) / (double)h);
            var inside = nx is >= 0 and <= 1 && ny is >= 0 and <= 1;
            var shape = SafeShape(display);
            lock (Samples)
            {
                if (inside && (Samples.Count == 0 || Samples[^1].X != nx || Samples[^1].Y != ny || Samples[^1].Shape != shape)) Samples.Add(new(t.TotalSeconds, nx, ny, shape));
                for (var b = 0; b < 3; b++)
                    if ((buttons & 1 << b) != 0 && (held & 1 << b) == 0 && inside)
                        Clicks.Add(new ClickEvent { Start = t, X = nx, Y = ny, Button = (PointerButton)b });
            }
            held = buttons;
        }
        if (display != 0) X11.XCloseDisplay(display);
    }

    /// <summary>A pointer report from the Wayland helper: where it is in the shared picture, or that it's hidden.</summary>
    public void Feed(int x, int y, int width, int height, bool visible, int shape)
    {
        if (clock() is not { } t || width <= 0 || height <= 0) return;
        lock (Samples)
        {
            var (ax, ay) = InArea(x / (double)width, y / (double)height);
            visible &= ax is >= 0 and <= 1 && ay is >= 0 and <= 1; // outside the recorded area
            var s = new CursorSample(t.TotalSeconds, visible ? ax : Samples.LastOrDefault().X, visible ? ay : Samples.LastOrDefault().Y, visible ? shape : -1);
            if (Samples.Count == 0 || Samples[^1] with { T = s.T } != s) Samples.Add(s);
        }
    }

    /// <summary>A new pointer picture from the Wayland helper, as raw 4-byte pixels. Returns its shape number.</summary>
    public int FeedPicture(byte[] pixels, int width, int height, int hotX, int hotY, bool rgba)
    {
        var bitmap = new SKBitmap(new SKImageInfo(width, height, rgba ? SKColorType.Rgba8888 : SKColorType.Bgra8888, SKAlphaType.Unpremul));
        Marshal.Copy(pixels, 0, bitmap.GetPixels(), Math.Min(pixels.Length, width * height * 4));
        if (Pictures.Count == 0 && height > 8) PointerPixels = height;
        return Keep(Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(pixels)), bitmap, hotX, hotY, PointerPixels / 32);
    }

    private int Keep(string key, SKBitmap bitmap, double hotX, double hotY, double pixelsPerUnit)
    {
        lock (Pictures)
        {
            if (_known.TryGetValue(key, out var id)) { bitmap.Dispose(); return id; }
            id = 100 + Pictures.Count;
            _known[key] = id;
            Pictures.Add((new PointerPicture(id, hotX, hotY, pixelsPerUnit), bitmap));
            return id;
        }
    }

    private int SafeShape(nint display)
    {
        try { return OperatingSystem.IsWindows() ? WindowsShape() : X11Shape(display); }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or ExternalException) { return 0; } // an arrow is the best guess
    }

    // ---------------- Windows ----------------

    private Dictionary<nint, PointerKind>? _standard;
    private nint _lastHandle; private int _lastShape;

    private int WindowsShape()
    {
        var info = new Win32.CursorInfo { Size = Marshal.SizeOf<Win32.CursorInfo>() };
        if (!Win32.GetCursorInfo(ref info)) return _lastShape;
        if ((info.Flags & 1) == 0 || info.Handle == 0) return -1; // hidden, as while typing
        if (info.Handle == _lastHandle) return _lastShape;
        _standard ??= new()
        {
            [Win32.LoadCursorW(0, 32512)] = PointerKind.Arrow, [Win32.LoadCursorW(0, 32513)] = PointerKind.Text, [Win32.LoadCursorW(0, 32514)] = PointerKind.Wait,
            [Win32.LoadCursorW(0, 32515)] = PointerKind.Crosshair, [Win32.LoadCursorW(0, 32642)] = PointerKind.ResizeDiagonal, [Win32.LoadCursorW(0, 32643)] = PointerKind.ResizeOtherDiagonal,
            [Win32.LoadCursorW(0, 32644)] = PointerKind.ResizeHorizontal, [Win32.LoadCursorW(0, 32645)] = PointerKind.ResizeVertical, [Win32.LoadCursorW(0, 32646)] = PointerKind.Move,
            [Win32.LoadCursorW(0, 32648)] = PointerKind.NotAllowed, [Win32.LoadCursorW(0, 32649)] = PointerKind.Hand, [Win32.LoadCursorW(0, 32650)] = PointerKind.Busy,
        };
        _lastHandle = info.Handle;
        _lastShape = _standard.TryGetValue(info.Handle, out var kind) ? (int)kind : CaptureWindows(info.Handle);
        return _lastShape;
    }

    /// <summary>
    /// Draws an unusual pointer large (128 pixels) onto black and onto white and works out its see-through parts
    /// from the difference, which also copes with old two-colour pointers.
    /// </summary>
    private int CaptureWindows(nint cursor)
    {
        const int size = 128;
        if (!Win32.GetIconInfo(cursor, out var icon)) return 0;
        try
        {
            var native = Win32.BitmapSize(icon.Mask) is { Width: > 0 } m ? (icon.Color == 0 ? m with { Height = m.Height / 2 } : m) : (Width: 32, Height: 32);
            var onBlack = Win32.Render(cursor, size, 0xFF000000); var onWhite = Win32.Render(cursor, size, 0xFFFFFFFF);
            if (onBlack is null || onWhite is null) return 0;
            var bitmap = new SKBitmap(new SKImageInfo(size, size, SKColorType.Bgra8888, SKAlphaType.Unpremul));
            var pixels = new byte[size * size * 4];
            for (var i = 0; i < size * size; i++)
            {
                var o = i * 4;
                int diff = (onWhite[o] - onBlack[o] + onWhite[o + 1] - onBlack[o + 1] + onWhite[o + 2] - onBlack[o + 2]) / 3;
                var alpha = Math.Clamp(255 - diff, 0, 255);
                pixels[o + 3] = (byte)alpha;
                for (var c = 0; c < 3; c++) pixels[o + c] = alpha == 0 ? (byte)0 : (byte)Math.Clamp(onBlack[o + c] * 255 / alpha, 0, 255);
            }
            Marshal.Copy(pixels, 0, bitmap.GetPixels(), pixels.Length);
            var scale = (double)size / native.Width;
            return Keep(Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(pixels)), bitmap, icon.HotX * scale, icon.HotY * scale, size / 32.0);
        }
        finally { if (icon.Mask != 0) Win32.DeleteObject(icon.Mask); if (icon.Color != 0) Win32.DeleteObject(icon.Color); }
    }

    // ---------------- X11 ----------------

    private nuint _lastSerial = nuint.MaxValue;

    private int X11Shape(nint display)
    {
        var p = XFixes.XFixesGetCursorImage(display);
        if (p == 0) return _lastShape;
        try
        {
            var image = Marshal.PtrToStructure<XFixes.CursorImage>(p);
            if (image.Serial == _lastSerial) return _lastShape;
            _lastSerial = image.Serial;
            var name = image.Name != 0 ? Marshal.PtrToStringAnsi(image.Name) ?? "" : "";
            if (StandardName(name) is { } kind)
            {
                if (kind == PointerKind.Arrow && image.Height > 8) PointerPixels = image.Height;
                return _lastShape = (int)kind;
            }
            if (image.Width == 0 || image.Height == 0) return _lastShape = -1;
            // Pixels come as one premultiplied ARGB value per C long.
            var count = image.Width * image.Height;
            var longs = new long[count];
            Marshal.Copy(image.Pixels, longs, 0, count);
            var bytes = new byte[count * 4];
            for (var i = 0; i < count; i++) BitConverter.GetBytes((uint)longs[i]).CopyTo(bytes, i * 4); // little-endian: B, G, R, A
            var bitmap = new SKBitmap(new SKImageInfo(image.Width, image.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
            Marshal.Copy(bytes, 0, bitmap.GetPixels(), bytes.Length);
            return _lastShape = Keep("x11:" + Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(bytes)), bitmap, image.HotX, image.HotY, PointerPixels / 32);
        }
        finally { X11.XFree(p); }
    }

    /// <summary>Cursor theme names (X11 and CSS) for the standard pointers.</summary>
    public static PointerKind? StandardName(string name) => name switch
    {
        "left_ptr" or "default" or "arrow" or "top_left_arrow" or "" => PointerKind.Arrow,
        "xterm" or "text" or "ibeam" or "vertical-text" => PointerKind.Text,
        "hand1" or "hand2" or "pointer" or "pointing_hand" or "hand" => PointerKind.Hand,
        "watch" or "wait" => PointerKind.Wait,
        "left_ptr_watch" or "progress" or "half-busy" => PointerKind.Busy,
        "crosshair" or "cross" or "tcross" or "cell" => PointerKind.Crosshair,
        "sb_h_double_arrow" or "ew-resize" or "col-resize" or "h_double_arrow" or "size_hor" or "e-resize" or "w-resize" => PointerKind.ResizeHorizontal,
        "sb_v_double_arrow" or "ns-resize" or "row-resize" or "v_double_arrow" or "size_ver" or "n-resize" or "s-resize" => PointerKind.ResizeVertical,
        "nwse-resize" or "bd_double_arrow" or "size_fdiag" or "nw-resize" or "se-resize" => PointerKind.ResizeDiagonal,
        "nesw-resize" or "fd_double_arrow" or "size_bdiag" or "ne-resize" or "sw-resize" => PointerKind.ResizeOtherDiagonal,
        "fleur" or "move" or "all-scroll" or "size_all" or "grabbing" => PointerKind.Move,
        "not-allowed" or "crossed_circle" or "forbidden" or "no-drop" or "circle" => PointerKind.NotAllowed,
        _ => null,
    };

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

internal static class XFixes
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct CursorImage
    {
        public short X, Y;
        public ushort Width, Height, HotX, HotY;
        public nuint Serial;
        public nint Pixels;
        public nuint Atom;
        public nint Name;
    }
    [DllImport("libXfixes.so.3")] internal static extern nint XFixesGetCursorImage(nint display);
}
