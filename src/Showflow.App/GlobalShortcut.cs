using System.IO.Pipes;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace Showflow.App;

/// <summary>
/// Ctrl+Shift+R from any app, to start or stop recording. Windows registers it with the system; X11 grabs it on the
/// desktop. Wayland desktops don't let apps listen for keys, so there the desktop's own shortcut settings run
/// "Showflow --toggle-recording", which reaches the running Showflow through <see cref="Listen"/>.
/// </summary>
internal static class GlobalShortcut
{
    public const string Keys = "Ctrl+Shift+R";
    public const string ToggleArgument = "--toggle-recording";

    /// <summary>Whether the shortcut works from other apps here without the desktop's own settings.</summary>
    public static bool Works { get; private set; }

    public static bool CanListenHere => OperatingSystem.IsWindows() || OperatingSystem.IsLinux() && !Media.Capture.CaptureSources.IsWayland;

    /// <summary>Starts listening; <paramref name="pressed"/> runs on a background thread.</summary>
    public static void Start(Action pressed)
    {
        Listen(pressed);
        if (!CanListenHere) return;
        var thread = new Thread(() =>
        {
            try { if (OperatingSystem.IsWindows()) RunWindows(pressed); else RunX11(pressed); }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or ExternalException) { Works = false; }
        }) { IsBackground = true, Name = "Global shortcut" };
        thread.Start();
    }

    // ---------------- Windows ----------------

    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(nint hWnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern int GetMessageW(out Msg msg, nint hWnd, uint min, uint max);
    [StructLayout(LayoutKind.Sequential)] private struct Msg { public nint Hwnd; public uint Message; public nint W, L; public uint Time; public int X, Y; }

    private static void RunWindows(Action pressed)
    {
        const uint Control = 0x2, Shift = 0x4, NoRepeat = 0x4000, WmHotkey = 0x312;
        Works = RegisterHotKey(0, 1, Control | Shift | NoRepeat, 'R'); // to this thread's queue
        if (!Works) return; // another app has it
        while (GetMessageW(out var m, 0, 0, 0) > 0)
            if (m.Message == WmHotkey) pressed();
    }

    // ---------------- X11 ----------------

    [DllImport("libX11.so.6")] private static extern nint XOpenDisplay(string? name);
    [DllImport("libX11.so.6")] private static extern nint XDefaultRootWindow(nint d);
    [DllImport("libX11.so.6")] private static extern int XKeysymToKeycode(nint d, nint keysym);
    [DllImport("libX11.so.6")] private static extern int XGrabKey(nint d, int keycode, uint modifiers, nint window, bool ownerEvents, int pointerMode, int keyboardMode);
    [DllImport("libX11.so.6")] private static extern int XSelectInput(nint d, nint w, long mask);
    [DllImport("libX11.so.6")] private static extern int XPending(nint d);
    [DllImport("libX11.so.6")] private static extern int XNextEvent(nint d, byte[] e);
    [DllImport("libX11.so.6")] private static extern int XSync(nint d, bool discard);

    private static void RunX11(Action pressed)
    {
        var d = XOpenDisplay(null);
        if (d == 0) return;
        var root = XDefaultRootWindow(d);
        var code = XKeysymToKeycode(d, 0x72); // XK_r
        const uint Shift = 1, Lock = 2, Control = 4, NumLock = 16;
        // Also with Caps Lock and Num Lock on, which count as modifiers to X.
        foreach (var extra in new uint[] { 0, Lock, NumLock, Lock | NumLock })
            XGrabKey(d, code, Control | Shift | extra, root, false, 1, 1);
        XSync(d, false);
        Works = true;
        var e = new byte[192];
        while (true)
        {
            if (XPending(d) == 0) { Thread.Sleep(40); continue; }
            XNextEvent(d, e);
            if (BitConverter.ToInt32(e, 0) == 2) pressed(); // KeyPress
        }
    }

    // ---------------- One Showflow telling another ----------------

    private static string Address => OperatingSystem.IsWindows()
        ? $"showflow-{Environment.UserName}"
        : Path.Combine(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } run ? run : Path.GetTempPath(), $"showflow-{Environment.UserName}.sock");

    /// <summary>Asks a running Showflow to start or stop recording. False when none is running.</summary>
    public static bool Tell(string message = "toggle")
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var pipe = new NamedPipeClientStream(".", Address, PipeDirection.Out);
                pipe.Connect(500);
                pipe.Write(Encoding.UTF8.GetBytes(message));
                return true;
            }
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            socket.Connect(new UnixDomainSocketEndPoint(Address));
            socket.Send(Encoding.UTF8.GetBytes(message));
            return true;
        }
        catch (Exception e) when (e is IOException or TimeoutException or SocketException or UnauthorizedAccessException) { return false; }
    }

    private static void Listen(Action pressed)
    {
        if (Tell("ping")) return; // another Showflow is already listening; never take its address
        var thread = new Thread(() =>
        {
            try
            {
                if (OperatingSystem.IsWindows())
                    while (true)
                    {
                        using var pipe = new NamedPipeServerStream(Address, PipeDirection.In, 1);
                        pipe.WaitForConnection();
                        var buffer = new byte[64];
                        if (Encoding.UTF8.GetString(buffer, 0, pipe.Read(buffer)) == "toggle") pressed();
                    }
                File.Delete(Address);
                using var server = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                server.Bind(new UnixDomainSocketEndPoint(Address));
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(Address, UnixFileMode.UserRead | UnixFileMode.UserWrite); // only this user
                server.Listen(4);
                while (true)
                {
                    using var client = server.Accept();
                    var buffer = new byte[64];
                    if (Encoding.UTF8.GetString(buffer, 0, client.Receive(buffer)) == "toggle") pressed();
                }
            }
            catch (Exception e) when (e is IOException or SocketException or UnauthorizedAccessException) { } // another Showflow is listening
        }) { IsBackground = true, Name = "Showflow messages" };
        thread.Start();
    }
}
