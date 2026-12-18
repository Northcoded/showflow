using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Showflow.Core;

namespace Showflow.Media;

/// <summary>
/// Talks to an Ollama server the user runs themselves, on this computer or another one of theirs. Showflow sends
/// it transcript text only. There is no built-in cloud service and no default remote address.
/// </summary>
public sealed class Ollama
{
    public const string DefaultServer = "http://localhost:11434";
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };
    public Uri Server { get; }

    public Ollama(string server) => Server = new Uri(Address(server) + "/");

    /// <summary>"thebox", "192.168.4.25" or "localhost:11434" all become a full address with Ollama's usual port.</summary>
    public static string Address(string typed)
    {
        var s = typed.Trim();
        if (s.Length == 0) return DefaultServer;
        var scheme = s.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0 && s[(scheme + 3)..].Trim('/').Length == 0) throw new MediaException($"\"{s}\" isn't a server address. Try something like localhost or 192.168.1.20.");
        s = s.TrimEnd('/');
        if (!s.Contains("://")) s = "http://" + s;
        if (!Uri.TryCreate(s, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https") || u.Host.Length == 0)
            throw new MediaException($"\"{typed.Trim()}\" isn't a server address. Try something like localhost or 192.168.1.20.");
        var port = s.IndexOf(':', s.IndexOf("://") + 3) > 0 ? u.Port : 11434; // no port typed: Ollama's, not the web's
        return $"{u.Scheme}://{u.Host}:{port}{u.AbsolutePath.TrimEnd('/')}";
    }

    /// <summary>The models on the server, by name, smallest first.</summary>
    public async Task<List<string>> ModelsAsync(CancellationToken ct = default)
    {
        using var quick = CancellationTokenSource.CreateLinkedTokenSource(ct);
        quick.CancelAfter(TimeSpan.FromSeconds(6));
        try
        {
            using var r = await Http.GetAsync(new Uri(Server, "api/tags"), quick.Token);
            if (!r.IsSuccessStatusCode) throw new MediaException($"{Server.Authority} answered, but not like Ollama does ({(int)r.StatusCode}).");
            var o = await r.Content.ReadFromJsonAsync<JsonObject>(quick.Token);
            return (o?["models"] as JsonArray ?? []).OfType<JsonObject>()
                .Where(m => !(m["name"]?.GetValue<string>() ?? "").Contains("embed")) // embedding models can't write
                .OrderBy(m => m["size"]?.GetValue<long>() ?? 0).Select(m => m["name"]!.GetValue<string>()).ToList();
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException) { throw Unreachable(e); }
    }

    /// <summary>
    /// Asks for an answer shaped by a JSON schema and returns its text. Progress is a guess from the length of the
    /// answer so far, since a model never says how much more it will write.
    /// </summary>
    public async Task<string> AskAsync(string model, string instructions, string prompt, JsonObject schema, int expectedLetters, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var context = Math.Clamp((int)Math.Ceiling((prompt.Length / 3.2 + expectedLetters / 2.5 + 600) / 1024) * 1024, 4096, 16384);
        var body = new JsonObject
        {
            ["model"] = model,
            ["messages"] = new JsonArray(new JsonObject { ["role"] = "system", ["content"] = instructions }, new JsonObject { ["role"] = "user", ["content"] = prompt }),
            ["format"] = schema,
            ["stream"] = true,
            ["think"] = false,
            ["options"] = new JsonObject { ["temperature"] = 0.3, ["num_ctx"] = context },
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(Server, "api/chat")) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        HttpResponseMessage response;
        try { response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct); }
        catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or TaskCanceledException) { throw Unreachable(e); }
        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var error = await response.Content.ReadAsStringAsync(ct);
                try { error = JsonNode.Parse(error)?["error"]?.GetValue<string>() ?? error; } catch (JsonException) { }
                if (response.StatusCode == HttpStatusCode.NotFound && error.Contains("not found")) throw new MediaException($"The model {model} isn't on {Server.Authority} any more. Pick another one on the main screen.");
                if (error.Contains("does not support thinking")) return await AskAsync(model, instructions, prompt, schema, expectedLetters, progress, ct);
                throw new MediaException($"Ollama couldn't answer: {error.Trim()}");
            }
            var answer = new StringBuilder();
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct));
            while (await reader.ReadLineAsync(ct) is { } line)
            {
                if (line.Length == 0) continue;
                var chunk = JsonNode.Parse(line);
                if (chunk?["error"]?.GetValue<string>() is { } failed) throw new MediaException($"Ollama stopped: {failed}");
                answer.Append(chunk?["message"]?["content"]?.GetValue<string>());
                progress?.Report(Math.Min(0.95, 0.05 + 0.9 * answer.Length / Math.Max(1, expectedLetters)));
                if (chunk?["done"]?.GetValue<bool>() == true) break;
            }
            progress?.Report(1);
            return answer.ToString();
        }
    }

    private MediaException Unreachable(Exception e) => new(
        (e.InnerException as SocketException ?? e as SocketException)?.SocketErrorCode == SocketError.HostNotFound
            ? $"Couldn't find {Server.Host} on your network. Check the address."
            : $"Couldn't reach Ollama at {Server.Authority}. Check that it's running there, and if it's on another computer, that Ollama listens on the network (OLLAMA_HOST=0.0.0.0) and the port is open.");

    /// <summary>Writes a title, summary and chapters for a recording. Sends the transcript only.</summary>
    public async Task<Suggestions> SuggestAsync(string model, RecordingProject p, Request want, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var lines = Assistant.Lines(p);
        if (lines.Count == 0) throw new MediaException("Write a transcript first: the assistant works from what was said.");
        var expected = (want.Title ? 60 : 0) + (want.Summary ? 450 : 0) + (want.Chapters ? 170 * Assistant.ChapterCount(Timeline.OutputDuration(p)).Most : 0) + 40;
        var prompt = Assistant.Prompt(p, lines, want);
        for (var attempt = 1; ; attempt++)
        {
            var reply = await AskAsync(model, Assistant.Instructions, prompt, Assistant.Schema(want), expected, progress, ct);
            try { return Assistant.Read(reply, lines, want); }
            catch (FormatException) when (attempt < 2) { } // small models slip now and then; one more go usually works
            catch (FormatException e) { throw new MediaException(e.Message); }
        }
    }
}
