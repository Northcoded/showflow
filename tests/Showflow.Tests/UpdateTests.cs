using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Showflow.App;
using Xunit;

namespace Showflow.Tests;

public class UpdateTests
{
    private static JsonArray Releases(string tag, string? digest, long size) => JsonNode.Parse($$"""
        [{ "tag_name": "{{tag}}", "name": "Showflow proof of concept {{tag[4..]}}", "html_url": "https://github.com/Northcoded/showflow/releases/tag/{{tag}}", "body": "## What's new\n- **Faster** export\n- Copy file",
           "assets": [
             { "name": "Showflow.AppImage", "size": {{size}}, "digest": {{(digest is null ? "null" : $"\"sha256:{digest}\"")}}, "browser_download_url": "https://example.invalid/Showflow.AppImage" },
             { "name": "Showflow.exe", "size": {{size}}, "digest": {{(digest is null ? "null" : $"\"sha256:{digest}\"")}}, "browser_download_url": "https://example.invalid/Showflow.exe" } ] }]
        """)!.AsArray();

    [Fact]
    public void OffersOnlyNewerBuildsWithThisSystemsFile()
    {
        Assert.Null(Updates.Parse(Releases("poc-42", null, 10), "poc-42"));
        Assert.Null(Updates.Parse(Releases("poc-41", null, 10), "poc-42"));
        Assert.Null(Updates.Parse(Releases("poc-50", null, 10), "development build")); // hand-built: never replaced
        var r = Updates.Parse(Releases("poc-43", "ab12", 10), "poc-42")!;
        Assert.Equal("poc-43", r.Tag);
        Assert.Equal("ab12", r.Sha256);
        Assert.EndsWith(OperatingSystem.IsWindows() ? "Showflow.exe" : "Showflow.AppImage", r.File);
        Assert.Equal("What's new\n• Faster export\n• Copy file", UpdateWindow.Plain(r.Notes));
    }

    /// <summary>Downloads, checks the SHA-256 and replaces the file; a download that doesn't match changes nothing.</summary>
    [Fact]
    public async Task DownloadsChecksAndReplaces()
    {
        var dir = Directory.CreateTempSubdirectory("showflow-update").FullName;
        var port = Random.Shared.Next(20000, 60000);
        using var server = new HttpListener();
        server.Prefixes.Add($"http://127.0.0.1:{port}/");
        server.Start();
        var body = new byte[300_000]; Random.Shared.NextBytes(body);
        _ = Task.Run(async () =>
        {
            while (server.IsListening)
            {
                HttpListenerContext c;
                try { c = await server.GetContextAsync(); } catch { break; }
                c.Response.ContentLength64 = body.Length;
                await c.Response.OutputStream.WriteAsync(body);
                c.Response.Close();
            }
        });
        try
        {
            var target = Path.Combine(dir, OperatingSystem.IsWindows() ? "Showflow.exe" : "Showflow.AppImage");
            await File.WriteAllTextAsync(target, "old");
            var url = $"http://127.0.0.1:{port}/Showflow";
            var sha = Convert.ToHexStringLower(SHA256.HashData(body));

            var wrong = new Updates.Release("poc-43", "t", "u", "", url, body.Length, new string('0', 64));
            await Assert.ThrowsAsync<IOException>(() => Updates.DownloadAsync(wrong, target, new Progress<double>(), default));
            Assert.Equal("old", await File.ReadAllTextAsync(target));
            Assert.False(File.Exists(target + ".download"));

            var right = wrong with { Sha256 = sha };
            var file = await Updates.DownloadAsync(right, target, new Progress<double>(), default);
            Updates.Install(file, target);
            Assert.Equal(body, await File.ReadAllBytesAsync(target));
            if (!OperatingSystem.IsWindows()) Assert.True(File.GetUnixFileMode(target).HasFlag(UnixFileMode.UserExecute));
            else Assert.True(File.Exists(target + ".old"));
        }
        finally { server.Stop(); Directory.Delete(dir, true); }
    }
}
