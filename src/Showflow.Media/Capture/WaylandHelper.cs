using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Showflow.Media.Capture;

internal sealed class NoPictureException() : MediaException("Your desktop agreed to share, but sent no picture. Please try again.");

/// <summary>Runs native/linux/showflow-capture, which asks the desktop for permission and delivers frames through a FIFO.</summary>
internal sealed class WaylandHelper : IDisposable
{
    private readonly Process _process;
    private readonly string _folder = Directory.CreateTempSubdirectory("showflow-").FullName;
    private readonly TaskCompletionSource<(int, int, string)> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _granted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public string Fifo => Path.Combine(_folder, "frames");
    internal static bool UsesTestSource => Environment.GetEnvironmentVariable("SHOWFLOW_TEST_NODE") is { Length: > 0 };
    public string? Closed { get; private set; }
    [DllImport("libc", SetLastError = true)] private static extern int mkfifo(string path, uint mode);

    /// <summary>"metadata" when the desktop sends the pointer beside the picture instead of in it.</summary>
    public string CursorMode { get; private set; } = "";
    /// <summary>The pointer moved (x, y within the picture of width × height) or was hidden.</summary>
    public event Action<int, int, int, int, bool>? CursorMoved;
    /// <summary>A new pointer picture: raw 4-byte pixels, size, hotspot, and whether the bytes are RGBA.</summary>
    public event Action<byte[], int, int, int, int, bool>? CursorPicture;
    /// <summary>The shape number of the latest pointer picture, set by whoever handles <see cref="CursorPicture"/>.</summary>
    public int Shape { get; set; }

    public WaylandHelper(SourceKind kind, int fps, bool cursor, string? token, bool metadata = false)
    {
        var exe = Environment.GetEnvironmentVariable("SHOWFLOW_CAPTURE") is { Length: > 0 } e ? e : Path.Combine(AppContext.BaseDirectory, "showflow-capture");
        if (!File.Exists(exe)) throw new MediaException("The Wayland capture helper is missing. Please download Showflow again.");
        if (mkfifo(Fifo, 0b110_000_000) != 0) throw new MediaException("Could not create the frame pipe.");
        var info = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardInput = true };
        foreach (var a in new[] { "--fifo", Fifo, "--fps", fps.ToString(), "--source", kind == SourceKind.Window ? "window" : "monitor" }) info.ArgumentList.Add(a);
        if (!cursor) info.ArgumentList.Add("--no-cursor");
        else if (metadata) info.ArgumentList.Add("--cursor-metadata");
        if (!string.IsNullOrEmpty(token)) { info.ArgumentList.Add("--token"); info.ArgumentList.Add(token); }
        if (Environment.GetEnvironmentVariable("SHOWFLOW_TEST_NODE") is { Length: > 0 } node) { info.ArgumentList.Add("--node"); info.ArgumentList.Add(node); }
        try { _process = Process.Start(info)!; }
        catch (System.ComponentModel.Win32Exception x) { throw new MediaException("Wayland capture could not start: " + x.Message); }
        _ = Task.Run(ListenAsync);
    }

    private async Task ListenAsync()
    {
        var other = "";
        while (await _process.StandardError.ReadLineAsync() is { } line)
        {
            if (!line.StartsWith('{')) { other = line; continue; }
            using var json = JsonDocument.Parse(line);
            var e = json.RootElement;
            string Text(string name) => e.TryGetProperty(name, out var v) ? v.GetString() ?? "" : "";
            switch (Text("event"))
            {
                case "granted": _granted.TrySetResult(); break;
                case "cursor-mode": CursorMode = Text("mode"); break;
                case "cursor":
                    var shown = e.GetProperty("visible").GetInt32() == 1;
                    if (shown) CursorMoved?.Invoke(e.GetProperty("x").GetInt32(), e.GetProperty("y").GetInt32(), e.GetProperty("w").GetInt32(), e.GetProperty("h").GetInt32(), true);
                    else CursorMoved?.Invoke(0, 0, 1, 1, false);
                    break;
                case "cursor-shape":
                    try
                    {
                        var file = Text("file");
                        var bytes = await File.ReadAllBytesAsync(file);
                        File.Delete(file);
                        CursorPicture?.Invoke(bytes, e.GetProperty("w").GetInt32(), e.GetProperty("h").GetInt32(), e.GetProperty("hx").GetInt32(), e.GetProperty("hy").GetInt32(), e.GetProperty("rgba").GetInt32() == 1);
                    }
                    catch (IOException) { } // a lost pointer picture only means the arrow is drawn instead
                    break;
                case "ready": _ready.TrySetResult((e.GetProperty("width").GetInt32(), e.GetProperty("height").GetInt32(), Text("token"))); break;
                case "cancelled": _ready.TrySetException(new OperationCanceledException(Text("message"))); break;
                case "closed": Closed = Text("message"); _ready.TrySetException(new MediaException(Closed)); break;
                case "no-portal": _ready.TrySetException(new MediaException("Your desktop's screen-sharing service did not answer. " + Text("message"))); break;
                default: Closed = Text("message"); _ready.TrySetException(new MediaException(Text("message"))); break;
            }
        }
        _ready.TrySetException(new MediaException("Wayland capture stopped before it began. " + other));
    }

    /// <summary>
    /// Completes when the first frame has arrived. The user may take as long as they like in the desktop's own dialog,
    /// but once they have chosen, a picture that does not come is an error and not a reason to wait for ever.
    /// </summary>
    public async Task<(int Width, int Height, string Token)> ReadyAsync(CancellationToken ct)
    {
        await Task.WhenAny(_granted.Task, _ready.Task).WaitAsync(ct);
        try { return await _ready.Task.WaitAsync(TimeSpan.FromSeconds(8), ct); }
        catch (TimeoutException) { throw new NoPictureException(); }
    }

    public void Dispose()
    {
        try { _process.StandardInput.Close(); if (!_process.WaitForExit(4000)) _process.Kill(); }
        catch (Exception e) when (e is IOException or InvalidOperationException) { }
        _process.Dispose();
        try { Directory.Delete(_folder, true); } catch (IOException) { }
    }
}
