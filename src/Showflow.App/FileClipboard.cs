using System.Runtime.InteropServices;
using System.Text;

namespace Showflow.App;

/// <summary>
/// Puts a file on the Linux clipboard so it can be pasted into a file manager, a chat or an email. Avalonia's own file
/// format sends an empty list on X11 (checked with 11.3), so this owns the CLIPBOARD selection itself on its own display
/// connection and answers with the URI list, GNOME's copied-files (Nautilus, Dolphin) and the path as text. On Wayland
/// desktops Showflow runs through XWayland, which passes the selection on to Wayland apps.
/// </summary>
internal static class FileClipboard
{
    private static readonly object Gate = new();

    public static bool Available => OperatingSystem.IsLinux() && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"));

    /// <summary>Takes the clipboard with <paramref name="path"/>. Returns false if there's no X display.</summary>
    public static bool Copy(string path)
    {
        if (!Available) return false;
        var uri = new Uri(path).AbsoluteUri;
        var started = new TaskCompletionSource<bool>();
        var t = new Thread(() => Serve(path, uri, started)) { IsBackground = true, Name = "clipboard" };
        t.Start();
        return started.Task.Wait(3000) && started.Task.Result;
    }

    private static void Serve(string path, string uri, TaskCompletionSource<bool> started)
    {
        nint d;
        lock (Gate) d = XOpenDisplay(null);
        if (d == 0) { started.TrySetResult(false); return; }
        try
        {
            var win = XCreateSimpleWindow(d, XDefaultRootWindow(d), 0, 0, 1, 1, 0, 0, 0);
            nint A(string n) => XInternAtom(d, n, false);
            var clipboard = A("CLIPBOARD"); var targets = A("TARGETS"); var atom = A("ATOM"); var timestamp = A("TIMESTAMP");
            var utf8 = A("UTF8_STRING"); var text = A("STRING"); var plain = A("text/plain;charset=utf-8");
            var uris = A("text/uri-list"); var gnome = A("x-special/gnome-copied-files");
            var offers = new Dictionary<nint, byte[]>
            {
                [uris] = Encoding.UTF8.GetBytes(uri + "\r\n"),
                [gnome] = Encoding.UTF8.GetBytes("copy\n" + uri),
                [utf8] = Encoding.UTF8.GetBytes(path), [text] = Encoding.UTF8.GetBytes(path), [plain] = Encoding.UTF8.GetBytes(path),
            };
            XSetSelectionOwner(d, clipboard, win, 0);
            XFlush(d);
            if (XGetSelectionOwner(d, clipboard) != win) { started.TrySetResult(false); return; }
            started.TrySetResult(true);

            var e = new long[24];
            while (true)
            {
                XNextEvent(d, e);
                var type = (int)e[0];
                if (type == 29) return; // SelectionClear: something else was copied
                if (type != 30) continue; // SelectionRequest
                nint requestor = (nint)e[5], selection = (nint)e[6], target = (nint)e[7], property = (nint)e[8];
                long time = e[9];
                if (property == 0) property = target; // old clients
                if (target == targets)
                {
                    var list = new long[] { (long)targets, (long)timestamp, (long)uris, (long)gnome, (long)utf8, (long)text, (long)plain };
                    XChangeProperty(d, requestor, property, atom, 32, 0, list, list.Length);
                }
                else if (target == timestamp) { var now = new long[] { 0 }; XChangeProperty(d, requestor, property, A("INTEGER"), 32, 0, now, 1); }
                else if (offers.TryGetValue(target, out var bytes)) XChangeProperty(d, requestor, property, target, 8, 0, bytes, bytes.Length);
                else property = 0;
                var reply = new long[24];
                reply[0] = 31; reply[2] = 1; reply[3] = (long)d; // SelectionNotify, sent
                reply[4] = (long)requestor; reply[5] = (long)selection; reply[6] = (long)target; reply[7] = (long)property; reply[8] = time;
                XSendEvent(d, requestor, false, 0, reply);
                XFlush(d);
            }
        }
        catch (Exception) { started.TrySetResult(false); }
        finally { lock (Gate) XCloseDisplay(d); }
    }

    [DllImport("libX11.so.6")] private static extern nint XOpenDisplay(string? name);
    [DllImport("libX11.so.6")] private static extern int XCloseDisplay(nint d);
    [DllImport("libX11.so.6")] private static extern nint XDefaultRootWindow(nint d);
    [DllImport("libX11.so.6")] private static extern nint XCreateSimpleWindow(nint d, nint parent, int x, int y, uint w, uint h, uint border, ulong borderColor, ulong background);
    [DllImport("libX11.so.6")] private static extern nint XInternAtom(nint d, string name, bool onlyIfExists);
    [DllImport("libX11.so.6")] private static extern int XSetSelectionOwner(nint d, nint selection, nint owner, long time);
    [DllImport("libX11.so.6")] private static extern nint XGetSelectionOwner(nint d, nint selection);
    [DllImport("libX11.so.6")] private static extern int XNextEvent(nint d, [Out] long[] e);
    [DllImport("libX11.so.6")] private static extern int XSendEvent(nint d, nint w, bool propagate, long mask, long[] e);
    [DllImport("libX11.so.6")] private static extern int XFlush(nint d);
    [DllImport("libX11.so.6")] private static extern int XChangeProperty(nint d, nint w, nint property, nint type, int format, int mode, byte[] data, int count);
    [DllImport("libX11.so.6")] private static extern int XChangeProperty(nint d, nint w, nint property, nint type, int format, int mode, long[] data, int count);
}
