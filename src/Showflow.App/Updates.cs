using System.Diagnostics;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Showflow.App;

/// <summary>
/// Finds and installs newer builds from GitHub. Nothing is downloaded or replaced without asking: it checks which
/// release is newest (at most once a day, when Settings › General allows it), and you choose to update. Only the
/// release's own file for this system is fetched; nothing is sent. The download is checked against the size and
/// SHA-256 GitHub publishes before it replaces anything.
/// </summary>
internal static class Updates
{
    public const string Repository = "Northcoded/showflow";
    public const string Releases = $"https://github.com/{Repository}/releases";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15), DefaultRequestHeaders = { { "User-Agent", "Showflow" } } };
    private static readonly HttpClient Download = new() { Timeout = Timeout.InfiniteTimeSpan, DefaultRequestHeaders = { { "User-Agent", "Showflow" } } };

    /// <summary>Like "poc-12"; "development build" when built by hand.</summary>
    public static string Version
    {
        get
        {
            var v = typeof(Updates).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
            v = v.Split('+')[0];
            return v.StartsWith("poc-") ? v : "development build";
        }
    }
    public static string Platform => OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsLinux() ? "Linux" : "this system";
    public static int Number(string tag) => tag.StartsWith("poc-") && int.TryParse(tag[4..], out var n) ? n : 0;

    /// <summary>A release, with this system's file in it if there is one.</summary>
    public sealed record Release(string Tag, string Title, string Url, string Notes, string? File, long Size, string? Sha256);

    private static string AssetName => OperatingSystem.IsWindows() ? "Showflow.exe" : "Showflow.AppImage";

    /// <summary>The newest release if it is newer than this one; null if this is up to date or it can't be told.</summary>
    public static async Task<Release?> NewerAsync(CancellationToken ct = default)
    {
        // The repository's old name still redirects; it's the fallback if the new one can't be reached.
        HttpRequestException? failed = null;
        foreach (var repo in new[] { Repository, "nickmackenzie1/showflow" })
            try { return Parse(await Http.GetFromJsonAsync<JsonArray>($"https://api.github.com/repos/{repo}/releases?per_page=1", ct), Version); }
            catch (HttpRequestException e) { failed = e; }
        throw failed!;
    }

    /// <summary>The newest release in GitHub's list if it's newer than <paramref name="version"/>.</summary>
    internal static Release? Parse(JsonArray? list, string version)
    {
        if (list?.FirstOrDefault() is not JsonObject r || r["tag_name"]?.GetValue<string>() is not { } tag) return null;
        var mine = Number(version);
        if (mine == 0 || Number(tag) <= mine) return null;
        var asset = (r["assets"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(a => a["name"]?.GetValue<string>() == AssetName);
        var digest = asset?["digest"]?.GetValue<string>();
        return new(tag, r["name"]?.GetValue<string>() ?? tag, r["html_url"]?.GetValue<string>() ?? Releases, r["body"]?.GetValue<string>() ?? "",
            asset?["browser_download_url"]?.GetValue<string>(), asset?["size"]?.GetValue<long>() ?? 0,
            digest is not null && digest.StartsWith("sha256:") ? digest[7..] : null);
    }

    /// <summary>
    /// The file that gets replaced: the AppImage on Linux, Showflow.exe on Windows. Null for a development build or
    /// when the folder can't be written, so the update can only be offered as a download.
    /// </summary>
    public static string? Target
    {
        get
        {
            if (Number(Version) == 0) return null;
            var path = OperatingSystem.IsLinux() ? Environment.GetEnvironmentVariable("APPIMAGE") : OperatingSystem.IsWindows() ? Environment.ProcessPath : null;
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            if (OperatingSystem.IsWindows() && !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
            try
            {
                var probe = Path.Combine(Path.GetDirectoryName(path)!, $".showflow-write-{Environment.ProcessId}");
                File.WriteAllBytes(probe, []); File.Delete(probe);
                return path;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        }
    }

    /// <summary>Downloads the release's file next to the one it replaces and checks it. Returns the downloaded file.</summary>
    public static async Task<string> DownloadAsync(Release r, string target, IProgress<double> progress, CancellationToken ct)
    {
        if (r.File is null) throw new IOException($"{r.Title} has no file for {Platform}.");
        var temp = target + ".download";
        try
        {
            using var response = await Download.GetAsync(r.File, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? r.Size;
            await using (var from = await response.Content.ReadAsStreamAsync(ct))
            await using (var to = File.Create(temp))
            {
                var buffer = new byte[1 << 16]; long done = 0; int n;
                while ((n = await from.ReadAsync(buffer, ct)) > 0)
                {
                    await to.WriteAsync(buffer.AsMemory(0, n), ct);
                    done += n;
                    if (total > 0) progress.Report(Math.Min(1, (double)done / total));
                }
            }
            var size = new FileInfo(temp).Length;
            if (r.Size > 0 && size != r.Size) throw new IOException("The download was incomplete. Try again.");
            if (r.Sha256 is { } expected)
            {
                await using var file = File.OpenRead(temp);
                var actual = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct));
                if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase)) throw new IOException("The download didn’t match the release. Nothing was changed.");
            }
            return temp;
        }
        catch { try { File.Delete(temp); } catch (IOException) { } throw; }
    }

    /// <summary>
    /// Puts the downloaded file in place. The running copy keeps working: on Linux it was opened from the old file,
    /// which stays until Showflow closes; on Windows the running .exe is renamed aside and removed next time.
    /// </summary>
    public static void Install(string downloaded, string target)
    {
        if (OperatingSystem.IsWindows())
        {
            var old = target + ".old";
            if (File.Exists(old)) File.Delete(old);
            File.Move(target, old);
            try { File.Move(downloaded, target); }
            catch { File.Move(old, target); throw; } // put it back
        }
        else
        {
            File.SetUnixFileMode(downloaded, (UnixFileMode)0b111_101_101); // rwxr-xr-x
            File.Move(downloaded, target, overwrite: true);
        }
    }

    /// <summary>Starts the new copy, which waits for this one to close first.</summary>
    public static void Restart(string target)
    {
        var info = new ProcessStartInfo(target) { UseShellExecute = false };
        info.ArgumentList.Add(WaitArgument); info.ArgumentList.Add(Environment.ProcessId.ToString());
        Process.Start(info);
    }

    public const string WaitArgument = "--wait-for";

    /// <summary>After an update: waits (up to 15 s) for the old copy to close, and tidies what it left.</summary>
    public static void AfterUpdate(string[] args)
    {
        var i = Array.IndexOf(args, WaitArgument);
        if (i >= 0 && i + 1 < args.Length && int.TryParse(args[i + 1], out var pid))
            try { using var old = Process.GetProcessById(pid); old.WaitForExit(15000); }
            catch (ArgumentException) { } // already gone
        if (OperatingSystem.IsWindows() && Environment.ProcessPath is { } exe)
            try { File.Delete(exe + ".old"); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static void OpenInBrowser(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }
}
