using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Showflow.Media.Capture;

/// <summary>Runs native/linux/showflow-capture, which asks the desktop for permission and delivers frames through a FIFO.</summary>
internal sealed class WaylandHelper : IDisposable
{
    private readonly Process _process;
    private readonly string _folder = Directory.CreateTempSubdirectory("showflow-").FullName;
    private readonly TaskCompletionSource<(int, int, string)> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public string Fifo => Path.Combine(_folder, "frames");
    public string? Closed { get; private set; }
    [DllImport("libc", SetLastError = true)] private static extern int mkfifo(string path, uint mode);

    public WaylandHelper(SourceKind kind, int fps, bool cursor, string? token)
    {
        var exe = Environment.GetEnvironmentVariable("SHOWFLOW_CAPTURE") is { Length: > 0 } e ? e : Path.Combine(AppContext.BaseDirectory, "showflow-capture");
        if (!File.Exists(exe)) throw new MediaException("The Wayland capture helper is missing. Please download Showflow again.");
        if (mkfifo(Fifo, 0b110_000_000) != 0) throw new MediaException("Could not create the frame pipe.");
        var info = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardInput = true };
        foreach (var a in new[] { "--fifo", Fifo, "--fps", fps.ToString(), "--source", kind == SourceKind.Window ? "window" : "monitor" }) info.ArgumentList.Add(a);
        if (!cursor) info.ArgumentList.Add("--no-cursor");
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
                case "ready": _ready.TrySetResult((e.GetProperty("width").GetInt32(), e.GetProperty("height").GetInt32(), Text("token"))); break;
                case "cancelled": _ready.TrySetException(new OperationCanceledException(Text("message"))); break;
                case "closed": Closed = Text("message"); _ready.TrySetException(new MediaException(Closed)); break;
                case "no-portal": _ready.TrySetException(new MediaException("Your desktop's screen-sharing service did not answer. " + Text("message"))); break;
                default: Closed = Text("message"); _ready.TrySetException(new MediaException(Text("message"))); break;
            }
        }
        _ready.TrySetException(new MediaException("Wayland capture stopped before it began. " + other));
    }

    /// <summary>Completes when the user has picked a source in the desktop's own dialog and the first frame has arrived.</summary>
    public async Task<(int Width, int Height, string Token)> ReadyAsync(CancellationToken ct) => await _ready.Task.WaitAsync(ct);

    public void Dispose()
    {
        try { _process.StandardInput.Close(); if (!_process.WaitForExit(4000)) _process.Kill(); }
        catch (Exception e) when (e is IOException or InvalidOperationException) { }
        _process.Dispose();
        try { Directory.Delete(_folder, true); } catch (IOException) { }
    }
}
