using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json.Nodes;

namespace Showflow.App;

/// <summary>
/// Tells you when a newer build is out. Showflow never updates itself: it only asks GitHub which release is
/// newest, and only when Settings › General allows it.
/// </summary>
internal static class Updates
{
    public const string Releases = "https://github.com/nickmackenzie1/showflow/releases";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8), DefaultRequestHeaders = { { "User-Agent", "Showflow" } } };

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

    public sealed record Release(string Tag, string Title, string Url, string Notes);

    /// <summary>The newest release if it is newer than this one; null if this is up to date or it can't be told.</summary>
    public static async Task<Release?> NewerAsync()
    {
        var list = await Http.GetFromJsonAsync<JsonArray>("https://api.github.com/repos/nickmackenzie1/showflow/releases?per_page=1");
        if (list?.FirstOrDefault() is not JsonObject r || r["tag_name"]?.GetValue<string>() is not { } tag) return null;
        var mine = Number(Version);
        if (mine == 0 || Number(tag) <= mine) return null;
        return new(tag, r["name"]?.GetValue<string>() ?? tag, r["html_url"]?.GetValue<string>() ?? Releases, r["body"]?.GetValue<string>() ?? "");
    }

    public static void OpenInBrowser(string url)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }
}
