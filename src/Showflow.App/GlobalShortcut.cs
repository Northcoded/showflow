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
public enum ShortcutAction { Record, Pause, Region }

/// <summary>
/// The recording shortcuts, from any app: start or stop (Ctrl+Shift+R), pause or resume (Ctrl+Shift+P), and draw a
/// region and record (none until set). They can be changed in Settings › Shortcuts. Windows registers them with the
/// system; X11 grabs them on the desktop. Wayland desktops don't let apps listen for keys, so there the desktop's own
/// shortcut settings run "Showflow --toggle-recording" (or --pause-recording, --region-recording), which reaches the
/// running Showflow through <see cref="Listen"/>.
/// </summary>
internal static class GlobalShortcut
{
    public const string Keys = "Ctrl+Shift+R";
    public const string ToggleArgument = "--toggle-recording";
    public static readonly Dictionary<ShortcutAction, string> Arguments = new()
    {
        [ShortcutAction.Record] = ToggleArgument, [ShortcutAction.Pause] = "--pause-recording", [ShortcutAction.Region] = "--region-recording",
    };
    public static readonly Dictionary<ShortcutAction, string> Defaults = new()
    {
        [ShortcutAction.Record] = "Ctrl+Shift+R", [ShortcutAction.Pause] = "Ctrl+Shift+P", [ShortcutAction.Region] = "",
    };

    public static string KeysFor(ShortcutAction a) => Showflow.Storage.AppSettings.Current.Shortcuts.TryGetValue(a.ToString(), out var k) ? k : Defaults[a];

    /// <summary>Whether the shortcuts work from other apps here without the desktop's own settings.</summary>
    public static bool Works { get; private set; }
    public static bool CanListenHere => OperatingSystem.IsWindows() || OperatingSystem.IsLinux() && !Media.Capture.CaptureSources.IsWayland;

    private static Action<ShortcutAction>? _pressed;
    private static readonly object Gate = new();
    private static uint _windowsThread;
    private static volatile bool _x11Changed;
    /// <summary>Shortcuts another app already has, found when registering them (Windows).</summary>
    public static IReadOnlyCollection<ShortcutAction> Taken { get; private set; } = [];
    public static event Action? Changed;

    /// <summary>Starts listening; <paramref name="pressed"/> runs on a background thread.</summary>
    public static void Start(Action<ShortcutAction> pressed)
    {
        _pressed = pressed;
        Listen(pressed);
        if (!CanListenHere) return;
        var thread = new Thread(() =>
        {
            try { if (OperatingSystem.IsWindows()) RunWindows(); else RunX11(); }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or ExternalException) { Works = false; }
        }) { IsBackground = true, Name = "Global shortcuts" };
        thread.Start();
    }

    /// <summary>Registers the shortcuts again after they were changed.</summary>
    public static void Apply()
    {
        if (OperatingSystem.IsWindows() && _windowsThread != 0) PostThreadMessageW(_windowsThread, 0x8001, 0, 0);
        _x11Changed = true;
    }

    /// <summary>Splits "Ctrl+Shift+R" into modifiers and the key. Null when it can't be a shortcut that works from any app.</summary>
    public static (bool Ctrl, bool Shift, bool Alt, bool Super, string Key)? Parse(string keys)
    {
        if (string.IsNullOrWhiteSpace(keys)) return null;
        var parts = keys.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        bool ctrl = false, shift = false, alt = false, super = false; string? key = null;
        foreach (var p in parts)
            switch (p.ToLowerInvariant())
            {
                case "ctrl": ctrl = true; break;
                case "shift": shift = true; break;
                case "alt": alt = true; break;
                case "win" or "super" or "meta": super = true; break;
                default: key = p.ToUpperInvariant(); break;
            }
        // A letter, a digit or F1–F12, held with Ctrl, Alt or the Windows key: anything else would get in the way of typing.
        if (key is null || !(ctrl || alt || super)) return null;
        var ok = key.Length == 1 && char.IsAsciiLetterOrDigit(key[0]) || key.Length is 2 or 3 && key[0] == 'F' && int.TryParse(key[1..], out var f) && f is >= 1 and <= 12;
        return ok ? (ctrl, shift, alt, super, key) : null;
    }

    // ---------------- Windows ----------------

    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(nint hWnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(nint hWnd, int id);
    [DllImport("user32.dll")] private static extern int GetMessageW(out Msg msg, nint hWnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool PostThreadMessageW(uint thread, uint msg, nint w, nint l);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [StructLayout(LayoutKind.Sequential)] private struct Msg { public nint Hwnd; public uint Message; public nint W, L; public uint Time; public int X, Y; }

    private static void RunWindows()
    {
        _windowsThread = GetCurrentThreadId();
        void Register()
        {
            var taken = new List<ShortcutAction>();
            foreach (var a in Enum.GetValues<ShortcutAction>())
            {
                UnregisterHotKey(0, (int)a + 1);
                if (Parse(KeysFor(a)) is not var (ctrl, shift, alt, super, key)) continue;
                uint mods = 0x4000 | (alt ? 1u : 0) | (ctrl ? 2u : 0) | (shift ? 4u : 0) | (super ? 8u : 0); // MOD_NOREPEAT
                uint vk = key.Length == 1 ? key[0] : (uint)(0x70 + int.Parse(key[1..]) - 1);
                if (!RegisterHotKey(0, (int)a + 1, mods, vk)) taken.Add(a);
            }
            Taken = taken; Works = true; Changed?.Invoke();
        }
        Register();
        while (GetMessageW(out var m, 0, 0, 0) > 0)
        {
            if (m.Message == 0x312 && m.W >= 1 && m.W <= 3) _pressed?.Invoke((ShortcutAction)(m.W - 1)); // WM_HOTKEY
            else if (m.Message == 0x8001) Register(); // changed in Settings
        }
    }

    // ---------------- X11 ----------------

    [DllImport("libX11.so.6")] private static extern nint XOpenDisplay(string? name);
    [DllImport("libX11.so.6")] private static extern nint XDefaultRootWindow(nint d);
    [DllImport("libX11.so.6")] private static extern int XKeysymToKeycode(nint d, nint keysym);
    [DllImport("libX11.so.6")] private static extern int XGrabKey(nint d, int keycode, uint modifiers, nint window, bool ownerEvents, int pointerMode, int keyboardMode);
    [DllImport("libX11.so.6")] private static extern int XUngrabKey(nint d, int keycode, uint modifiers, nint window);
    [DllImport("libX11.so.6")] private static extern int XPending(nint d);
    [DllImport("libX11.so.6")] private static extern int XNextEvent(nint d, byte[] e);
    [DllImport("libX11.so.6")] private static extern int XSync(nint d, bool discard);

    private static void RunX11()
    {
        var d = XOpenDisplay(null);
        if (d == 0) return;
        var root = XDefaultRootWindow(d);
        const uint Shift = 1, Lock = 2, Control = 4, Mod1 = 8, NumLock = 16, Mod4 = 64;
        var grabbed = new Dictionary<(int Code, uint Mods), ShortcutAction>();
        void Grab()
        {
            foreach (var (code, mods) in grabbed.Keys) XUngrabKey(d, code, mods, root);
            grabbed.Clear();
            foreach (var a in Enum.GetValues<ShortcutAction>())
            {
                if (Parse(KeysFor(a)) is not var (ctrl, shift, alt, super, key)) continue;
                nint sym = key.Length == 1 ? char.ToLowerInvariant(key[0]) : 0xFFBE + int.Parse(key[1..]) - 1;
                var code = XKeysymToKeycode(d, sym);
                var mods = (ctrl ? Control : 0) | (shift ? Shift : 0) | (alt ? Mod1 : 0) | (super ? Mod4 : 0);
                // Also with Caps Lock and Num Lock on, which count as modifiers to X.
                foreach (var extra in new uint[] { 0, Lock, NumLock, Lock | NumLock })
                {
                    XGrabKey(d, code, mods | extra, root, false, 1, 1);
                    grabbed[(code, mods | extra)] = a;
                }
            }
            XSync(d, false);
            Works = true; Changed?.Invoke();
        }
        Grab();
        var e = new byte[192];
        while (true)
        {
            if (_x11Changed) { _x11Changed = false; Grab(); }
            if (XPending(d) == 0) { Thread.Sleep(40); continue; }
            XNextEvent(d, e);
            if (BitConverter.ToInt32(e, 0) != 2) continue; // KeyPress
            // XKeyEvent: type, serial, send_event, display, window, root, subwindow, time, x, y, x_root, y_root, state, keycode
            var state = BitConverter.ToUInt32(e, 80); var keycode = BitConverter.ToInt32(e, 84);
            if (grabbed.TryGetValue((keycode, state & (Shift | Lock | Control | Mod1 | NumLock | Mod4)), out var action)) _pressed?.Invoke(action);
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

    private static void Heard(string message, Action<ShortcutAction> pressed)
    {
        switch (message) { case "toggle": pressed(ShortcutAction.Record); break; case "pause": pressed(ShortcutAction.Pause); break; case "region": pressed(ShortcutAction.Region); break; }
    }

    private static void Listen(Action<ShortcutAction> pressed)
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
                        Heard(Encoding.UTF8.GetString(buffer, 0, pipe.Read(buffer)), pressed);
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
                    Heard(Encoding.UTF8.GetString(buffer, 0, client.Receive(buffer)), pressed);
                }
            }
            catch (Exception e) when (e is IOException or SocketException or UnauthorizedAccessException) { } // another Showflow is listening
        }) { IsBackground = true, Name = "Showflow messages" };
        thread.Start();
    }
}
