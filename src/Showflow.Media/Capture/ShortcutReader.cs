using System.Runtime.InteropServices;

namespace Showflow.Media.Capture;

/// <summary>
/// Notices keyboard shortcuts while recording, to show them as key badges. Privacy first:
/// - only when the person turned it on;
/// - only combinations held with Ctrl, Alt or the Windows/Super key, so ordinary typing is never seen;
/// - never Ctrl+Alt (or AltGr) with a character key, because that is how many keyboards type characters like @;
/// - it keeps only the name of the shortcut, never a stream of keys.
/// Wayland doesn't let apps see the keyboard, so it isn't available there.
/// </summary>
public sealed class ShortcutReader
{
    public static bool Supported => OperatingSystem.IsWindows() || OperatingSystem.IsLinux() && !CaptureSources.IsWayland;
    private readonly HashSet<int> _down = [];
    internal ShortcutReader() { }

    /// <summary>The shortcut pressed since the last call, like "Ctrl+Shift+S", or null.</summary>
    internal string? Read(nint display)
    {
        try { return OperatingSystem.IsWindows() ? ReadWindows() : ReadX11(display); }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    private static string Combine(bool ctrl, bool alt, bool shift, bool super, string key)
    {
        var parts = new List<string>();
        if (ctrl) parts.Add("Ctrl");
        if (alt) parts.Add("Alt");
        if (shift) parts.Add("Shift");
        if (super) parts.Add(OperatingSystem.IsWindows() ? "Win" : "Super");
        parts.Add(key);
        return string.Join("+", parts);
    }

    /// <summary>Whether a shortcut with these modifiers and this key may be shown.</summary>
    public static bool Allowed(bool ctrl, bool alt, bool super, bool character) => (ctrl || alt || super) && !(ctrl && alt && character);

    // ---------------- Windows ----------------

    private static bool Held(int vk) => Win32.GetAsyncKeyState(vk) < 0;

    private string? ReadWindows()
    {
        bool ctrl = Held(0x11), alt = Held(0x12), shift = Held(0x10), super = Held(0x5B) || Held(0x5C);
        string? found = null;
        foreach (var vk in Keys)
        {
            var down = Held(vk);
            if (!down) { _down.Remove(vk); continue; }
            if (!_down.Add(vk)) continue; // still held from before
            var (name, character) = Name(vk);
            if (found is null && Allowed(ctrl, alt, super, character)) found = Combine(ctrl, alt, shift, super, name);
        }
        return found;
    }

    private static readonly int[] Keys = [.. Enumerable.Range(0x41, 26), .. Enumerable.Range(0x30, 10), .. Enumerable.Range(0x70, 24),
        0x08, 0x09, 0x0D, 0x1B, 0x20, 0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2D, 0x2E, 0xBA, 0xBB, 0xBC, 0xBD, 0xBE, 0xBF, 0xC0, 0xDB, 0xDC, 0xDD, 0xDE];

    /// <summary>A key's label, and whether it types a character.</summary>
    private static (string, bool) Name(int vk) => vk switch
    {
        >= 0x41 and <= 0x5A => (((char)vk).ToString(), true),
        >= 0x30 and <= 0x39 => (((char)vk).ToString(), true),
        >= 0x70 and <= 0x87 => ($"F{vk - 0x6F}", false),
        0x08 => ("Backspace", false), 0x09 => ("Tab", false), 0x0D => ("Enter", false), 0x1B => ("Esc", false), 0x20 => ("Space", false),
        0x21 => ("Page Up", false), 0x22 => ("Page Down", false), 0x23 => ("End", false), 0x24 => ("Home", false),
        0x25 => ("←", false), 0x26 => ("↑", false), 0x27 => ("→", false), 0x28 => ("↓", false), 0x2D => ("Insert", false), 0x2E => ("Delete", false),
        0xBA => (";", true), 0xBB => ("=", true), 0xBC => (",", true), 0xBD => ("-", true), 0xBE => (".", true), 0xBF => ("/", true), 0xC0 => ("`", true),
        0xDB => ("[", true), 0xDC => ("\\", true), 0xDD => ("]", true), 0xDE => ("'", true),
        _ => ($"Key {vk}", true),
    };

    // ---------------- X11 ----------------

    private readonly byte[] _keymap = new byte[32];

    private string? ReadX11(nint display)
    {
        if (display == 0) return null;
        X11Keys.XQueryKeymap(display, _keymap);
        bool ctrl = false, alt = false, shift = false, super = false;
        var pressed = new List<(int Code, string Sym)>();
        for (var code = 8; code < 256; code++)
        {
            if ((_keymap[code / 8] & 1 << (code % 8)) == 0) { _down.Remove(code); continue; }
            var sym = X11Keys.Name(display, code);
            switch (sym)
            {
                case "Control_L" or "Control_R": ctrl = true; continue;
                case "Alt_L" or "Alt_R" or "Meta_L" or "Meta_R": alt = true; continue;
                case "ISO_Level3_Shift" or "Mode_switch": ctrl = alt = true; continue; // AltGr types characters
                case "Shift_L" or "Shift_R": shift = true; continue;
                case "Super_L" or "Super_R" or "Hyper_L" or "Hyper_R": super = true; continue;
            }
            if (_down.Add(code)) pressed.Add((code, sym));
        }
        foreach (var (_, sym) in pressed)
        {
            var (name, character) = X11Name(sym);
            if (name is not null && Allowed(ctrl, alt, super, character)) return Combine(ctrl, alt, shift, super, name);
        }
        return null;
    }

    private static (string?, bool) X11Name(string sym) => sym switch
    {
        { Length: 1 } => (sym.ToUpperInvariant(), true),
        "Return" or "KP_Enter" => ("Enter", false), "Tab" or "ISO_Left_Tab" => ("Tab", false), "Escape" => ("Esc", false), "space" => ("Space", false),
        "BackSpace" => ("Backspace", false), "Delete" => ("Delete", false), "Insert" => ("Insert", false), "Home" => ("Home", false), "End" => ("End", false),
        "Prior" => ("Page Up", false), "Next" => ("Page Down", false), "Left" => ("←", false), "Right" => ("→", false), "Up" => ("↑", false), "Down" => ("↓", false),
        "minus" => ("-", true), "equal" => ("=", true), "comma" => (",", true), "period" => (".", true), "slash" => ("/", true), "semicolon" => (";", true),
        "apostrophe" => ("'", true), "bracketleft" => ("[", true), "bracketright" => ("]", true), "backslash" => ("\\", true), "grave" => ("`", true),
        _ when sym.Length is 2 or 3 && sym[0] == 'F' && int.TryParse(sym[1..], out _) => (sym, false),
        _ => (null, true), // anything else is left out rather than guessed
    };
}

internal static class X11Keys
{
    private const string Lib = "libX11.so.6";
    [DllImport(Lib)] internal static extern int XQueryKeymap(nint display, byte[] keys);
    [DllImport(Lib)] private static extern nuint XkbKeycodeToKeysym(nint display, byte code, int group, int level);
    [DllImport(Lib)] private static extern nint XKeysymToString(nuint sym);
    private static readonly Dictionary<int, string> Cache = [];
    internal static string Name(nint display, int code)
    {
        if (Cache.TryGetValue(code, out var n)) return n;
        var sym = XkbKeycodeToKeysym(display, (byte)code, 0, 0);
        var p = sym == 0 ? 0 : XKeysymToString(sym);
        n = p == 0 ? "" : Marshal.PtrToStringAnsi(p) ?? "";
        Cache[code] = n;
        return n;
    }
}
