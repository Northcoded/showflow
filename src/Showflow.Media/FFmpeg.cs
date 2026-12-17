using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace Showflow.Media;

public sealed class MediaException(string message) : Exception(message);

public sealed record AudioStreamInfo(string? Title, string Description);
public sealed record MediaInfo(TimeSpan Duration, int Width, int Height, double FrameRate, IReadOnlyList<AudioStreamInfo> Audio)
{
    public bool HasVideo => Width > 0;
}

/// <summary>Finds and runs the FFmpeg that ships with Showflow.</summary>
public static partial class FFmpeg
{
    private static readonly Lazy<string> Found = new(Locate);
    public static string Executable => Found.Value;
    private static string Exe(string name) => OperatingSystem.IsWindows() && !Path.HasExtension(name) ? name + ".exe" : name;

    private static string Locate()
    {
        if (Environment.GetEnvironmentVariable("SHOWFLOW_FFMPEG") is { Length: > 0 } chosen) return chosen;
        var beside = Path.Combine(AppContext.BaseDirectory, Exe("ffmpeg"));
        if (File.Exists(beside)) return beside;
        if (Unpack("ffmpeg") is { } unpacked) return unpacked;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            if (dir.Length > 0 && File.Exists(Path.Combine(dir, Exe("ffmpeg")))) return Path.Combine(dir, Exe("ffmpeg"));
        throw new MediaException("The FFmpeg that ships with Showflow is missing. Please download Showflow again.");
    }

    /// <summary>The single-file Windows build carries FFmpeg and Whisper inside the EXE; they are unpacked once per version.</summary>
    internal static string? Unpack(string name, string subfolder = "")
    {
        using var packed = Assembly.GetEntryAssembly()?.GetManifestResourceStream(name + ".gz");
        if (packed is null) return null;
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Showflow", "runtime",
            Assembly.GetEntryAssembly()!.ManifestModule.ModuleVersionId.ToString("N"));
        var target = Path.Combine(folder, subfolder, Exe(name));
        if (File.Exists(target)) return target;
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temp = target + "." + Guid.NewGuid().ToString("N");
        using (var gz = new GZipStream(packed, CompressionMode.Decompress))
        using (var file = File.Create(temp)) gz.CopyTo(file);
        try { File.Move(temp, target); } catch (IOException) when (File.Exists(target)) { File.Delete(temp); }
        foreach (var old in Directory.GetDirectories(Path.GetDirectoryName(folder)!))
            if (old != folder) try { Directory.Delete(old, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return target;
    }

    public static string N(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);
    public static string N(TimeSpan v) => N(v.TotalSeconds);

    public static Process Start(IEnumerable<string> args, bool input = false, bool output = false)
    {
        var info = new ProcessStartInfo(Executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true,
            RedirectStandardInput = input, RedirectStandardOutput = output
        };
        if (!input) info.ArgumentList.Add("-nostdin");
        info.ArgumentList.Add("-hide_banner");
        foreach (var a in args) info.ArgumentList.Add(a);
        try { return Process.Start(info) ?? throw new MediaException("FFmpeg did not start."); }
        catch (System.ComponentModel.Win32Exception e) { throw new MediaException("FFmpeg could not start: " + e.Message); }
    }

    /// <summary>Runs to the end; throws with FFmpeg's own message if it fails.</summary>
    public static async Task<byte[]> RunAsync(IEnumerable<string> args, CancellationToken ct = default)
    {
        using var p = Start(["-loglevel", "error", .. args], output: true);
        await using var _ = ct.Register(() => Kill(p));
        var errors = p.StandardError.ReadToEndAsync(CancellationToken.None);
        using var output = new MemoryStream();
        await p.StandardOutput.BaseStream.CopyToAsync(output, CancellationToken.None);
        await p.WaitForExitAsync(CancellationToken.None);
        ct.ThrowIfCancellationRequested();
        if (p.ExitCode != 0) throw new MediaException(Summary(await errors));
        return output.ToArray();
    }

    /// <summary>Everything FFmpeg prints about itself or a file. The exit code is ignored: "-i file" alone always "fails".</summary>
    public static async Task<string> DescribeAsync(params string[] args)
    {
        using var p = Start(args, output: true);
        var output = p.StandardOutput.ReadToEndAsync();
        var errors = await p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();
        return await output + errors;
    }

    public static void Kill(Process p)
    {
        try { if (!p.HasExited) p.Kill(entireProcessTree: true); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    /// <summary>Stops a process and waits until it is gone, because Windows keeps its files locked until then.</summary>
    public static void End(Process? p)
    {
        if (p is null) return;
        Kill(p);
        try { p.WaitForExit(3000); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        p.Dispose();
    }

    public static string Summary(string errors)
    {
        var lines = errors.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return lines.Length == 0 ? "FFmpeg stopped unexpectedly." : string.Join(" ", lines.TakeLast(3));
    }

    public static async Task<MediaInfo> ProbeAsync(string file)
    {
        if (!File.Exists(file)) throw new MediaException("The recording file is missing: " + file);
        return ParseInfo(await DescribeAsync("-i", file));
    }

    public static MediaInfo ParseInfo(string text)
    {
        var duration = TimeSpan.Zero;
        if (DurationRegex().Match(text) is { Success: true } d)
            duration = new TimeSpan(0, int.Parse(d.Groups[1].Value), int.Parse(d.Groups[2].Value), 0) +
                       TimeSpan.FromSeconds(double.Parse(d.Groups[3].Value, CultureInfo.InvariantCulture));
        int w = 0, h = 0; double fps = 30;
        var audio = new List<AudioStreamInfo>();
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i].StartsWith("Output #", StringComparison.Ordinal)) break;
            var isVideo = w == 0 && lines[i].Contains("Stream #") && lines[i].Contains("Video:") && !lines[i].Contains("attached pic");
            var isAudio = lines[i].Contains("Stream #") && lines[i].Contains("Audio:");
            if (!isVideo && !isAudio) continue;
            string? title = null; var sideways = false;
            for (var j = i + 1; j < lines.Length && !lines[j].Contains("Stream #"); j++)
            {
                if (TitleRegex().Match(lines[j]) is { Success: true } t) title ??= t.Groups[1].Value.Trim();
                if (RotationRegex().Match(lines[j]) is { Success: true } r)
                    sideways = Math.Abs(Math.Abs(double.Parse(r.Groups[1].Value, CultureInfo.InvariantCulture)) % 180 - 90) < 1;
            }
            if (isAudio) { audio.Add(new(title, lines[i][(lines[i].IndexOf("Audio:", StringComparison.Ordinal) + 6)..].Trim())); continue; }
            var size = SizeRegex().Match(lines[i]);
            if (!size.Success) continue;
            (w, h) = (int.Parse(size.Groups[1].Value), int.Parse(size.Groups[2].Value));
            if (sideways) (w, h) = (h, w);
            if (FpsRegex().Match(lines[i]) is { Success: true } f) fps = double.Parse(f.Groups[1].Value, CultureInfo.InvariantCulture);
        }
        return new(duration, w, h, fps is > 1 and <= 120 ? fps : 30, audio);
    }

    [GeneratedRegex(@"Duration: (\d+):(\d+):(\d+\.?\d*)")] private static partial Regex DurationRegex();
    [GeneratedRegex(@"^\s+title\s*: (.+)$", RegexOptions.IgnoreCase)] private static partial Regex TitleRegex();
    [GeneratedRegex(@"rotation of (-?\d+\.?\d*)")] private static partial Regex RotationRegex();
    [GeneratedRegex(@", (\d{2,5})x(\d{2,5})")] private static partial Regex SizeRegex();
    [GeneratedRegex(@"([\d.]+) fps")] private static partial Regex FpsRegex();

    /// <summary>Reads exactly one frame; false at the end of the stream.</summary>
    internal static async ValueTask<bool> ReadFrameAsync(Stream s, Memory<byte> frame, CancellationToken ct)
    {
        var got = await s.ReadAtLeastAsync(frame, frame.Length, throwOnEndOfStream: false, ct);
        return got == frame.Length;
    }
}
