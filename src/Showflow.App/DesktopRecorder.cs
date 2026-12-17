using System.Diagnostics;

namespace Showflow.App;

internal sealed class DesktopRecorder : IDisposable
{
    private Process? _process;
    private Task<string>? _errors;
    public bool Active => _process is not null;
    public async Task StartAsync(string output)
    {
        if (Active) throw new InvalidOperationException("Already recording.");
        var info = new ProcessStartInfo
        {
            FileName = "ffmpeg", UseShellExecute = false, RedirectStandardInput = true,
            RedirectStandardError = true, CreateNoWindow = true
        };
        void Add(params string[] args) { foreach (var arg in args) info.ArgumentList.Add(arg); }
        Add("-hide_banner", "-loglevel", "error", "-n");
        if (OperatingSystem.IsWindows())
            Add("-f", "gdigrab", "-framerate", "30", "-i", "desktop");
        else if (OperatingSystem.IsLinux())
        {
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) ||
                string.Equals(Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"), "wayland", StringComparison.OrdinalIgnoreCase))
                throw new NotSupportedException("Wayland capture requires the upcoming PipeWire portal backend. Import remains available.");
            var display = Environment.GetEnvironmentVariable("DISPLAY");
            if (string.IsNullOrEmpty(display)) throw new NotSupportedException("No X11 display found.");
            Add("-f", "x11grab", "-framerate", "30", "-i", display);
        }
        else throw new NotSupportedException("Unsupported operating system.");
        Add("-vf", "pad=ceil(iw/2)*2:ceil(ih/2)*2", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", output);
        try { _process = Process.Start(info) ?? throw new InvalidOperationException("Unable to launch FFmpeg."); }
        catch (System.ComponentModel.Win32Exception) { throw new InvalidOperationException("FFmpeg is not installed or is not on PATH."); }
        _errors = _process.StandardError.ReadToEndAsync();
        await Task.Delay(700);
        if (_process.HasExited)
        {
            var error = await _errors;
            Dispose();
            throw new InvalidOperationException("Capture failed: " + error);
        }
    }

    public async Task StopAsync()
    {
        var process = _process ?? throw new InvalidOperationException("No recording.");
        try
        {
            if (!process.HasExited)
            {
                await process.StandardInput.WriteLineAsync("q");
                await process.StandardInput.FlushAsync();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                await process.WaitForExitAsync(timeout.Token);
            }
            if (process.ExitCode != 0)
                throw new InvalidOperationException("Capture failed: " + await _errors!);
        }
        finally { Dispose(); }
    }

    public void Dispose()
    {
        if (_process is null) return;
        if (!_process.HasExited) _process.Kill(entireProcessTree: true);
        _process.Dispose();
        _process = null;
    }
}
