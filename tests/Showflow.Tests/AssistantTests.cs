using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Showflow.Core;
using Showflow.Media;
using Xunit;

namespace Showflow.Tests;

public class AssistantTests
{
    private static TimeSpan S(double s) => TimeSpan.FromSeconds(s);
    private static CaptionEvent Says(double from, string text) => new() { Start = S(from), Duration = S(2), Text = text };
    private static readonly RecordingProject Talk = new()
    {
        Title = "Untitled recording", Client = "Northside Dental", Duration = S(120), Width = 640, Height = 360,
        Events = [Says(1, "Open the CRM and go to deals."), Says(4, "Click new deal."), Says(30, "Fill in the amount."), Says(60, "Um, wrong page."), Says(90, "Press save and you're done.")],
    };

    [Fact]
    public void ThePromptHoldsNumberedLinesButNotCutOnes()
    {
        var p = Timeline.RemoveRange(Talk, S(59), S(62));
        var lines = Assistant.Lines(p);
        Assert.Equal([1, 2, 3, 4], lines.Select(l => l.Number));
        Assert.DoesNotContain(lines, l => l.Text.Contains("wrong page"));
        var prompt = Assistant.Prompt(p, lines, new Request());
        Assert.Contains("1. Open the CRM and go to deals.", prompt);
        Assert.Contains("Northside Dental", prompt);
        Assert.Contains("\"chapters\"", prompt);
        Assert.DoesNotContain("\"summary\"", Assistant.Prompt(p, lines, new Request(Summary: false)));
        Assert.Equal(["title", "chapters"], ((JsonArray)Assistant.Schema(new Request(Summary: false))["required"]!).Select(n => n!.GetValue<string>()));
    }

    [Fact]
    public void LongTranscriptsAreShortenedToFit()
    {
        var p = Talk with { Duration = S(4000), Events = Enumerable.Range(0, 2000).Select(i => (EditorEvent)Says(i * 2, string.Join(" ", Enumerable.Repeat("word", 30)))).ToList() };
        var lines = Assistant.Lines(p);
        Assert.InRange(lines.Count, 300, 400);
        Assert.True(lines.Sum(l => l.Text.Length) <= Assistant.MaxLetters + lines.Count);
        Assert.Equal(S(0), lines[0].Start);
        Assert.Equal((2, 10), Assistant.ChapterCount(S(4000)));
        Assert.Equal((2, 2), Assistant.ChapterCount(S(40)));
    }

    [Fact]
    public void AnswersAreReadForgivingly()
    {
        var lines = Assistant.Lines(Talk);
        var reply = "<think>hmm</think>Sure! {\"title\": \"\\\"Create a deal in the CRM.\\\"\", \"summary\": \"Shows how  to add a deal.\", " +
            "\"chapters\": [{\"line\": 3, \"title\": \"Fill in the deal\", \"steps\": \"Type the amount.\"}, {\"line\": \"2\", \"title\": \"Start a deal\", \"steps\": \"Click New deal.\"}, " +
            "{\"line\": 2, \"title\": \"Again\", \"steps\": \"\"}, {\"line\": 99, \"title\": \"Made up\"}, {\"line\": 5.0, \"title\": \"Save it\", \"steps\": \"Press Save.\"}]}";
        var s = Assistant.Read(reply, lines, new Request());
        Assert.Equal("Create a deal in the CRM", s.Title);
        Assert.Equal("Shows how to add a deal.", s.Summary);
        Assert.Equal(["Start a deal", "Fill in the deal", "Save it"], s.Chapters.Select(c => c.Title));
        Assert.Equal(S(1), s.Chapters[0].Start); // the first chapter is pulled back to the start of the video
        Assert.Equal(S(30), s.Chapters[1].Start);
        Assert.Throws<FormatException>(() => Assistant.Read("I can't help with that.", lines, new Request()));
        Assert.Throws<FormatException>(() => Assistant.Read("{\"title\": \"Cut off", lines, new Request()));
        Assert.Throws<FormatException>(() => Assistant.Read("{\"chapters\": []}", lines, new Request()));
        Assert.Null(Assistant.Read(reply, lines, new Request(Title: false)).Title);
    }

    [Fact]
    public void ApplyingReplacesEarlierSuggestionsButKeepsYourMarkers()
    {
        var mine = new MarkerEvent { Start = S(31), Label = "My marker" };
        var p = Talk with { Events = [.. Talk.Events, mine] };
        var s = new Suggestions("Create a deal", "A summary.", [new(S(1), "Start", "Do it."), new(S(30), "Amount", null), new(S(90), "Save", null)]);
        var q = Assistant.Apply(p, s);
        Assert.Equal(("Create a deal", "A summary."), (q.Title, q.Summary));
        Assert.Equal(["Start", "My marker", "Save"], q.Events.OfType<MarkerEvent>().OrderBy(m => m.Start).Select(m => m.Label));
        Assert.Equal("Do it.", q.Events.OfType<MarkerEvent>().First(m => m.Label == "Start").Notes);
        var again = Assistant.Apply(q, new Suggestions(null, null, [new(S(4), "Only one", null)]));
        Assert.Equal(["My marker", "Only one"], again.Events.OfType<MarkerEvent>().Select(m => m.Label).Order());
        Assert.Equal("Create a deal", again.Title);
        Assert.Equal(Talk.Events.Count, again.Events.OfType<CaptionEvent>().Count());
    }

    [Theory]
    [InlineData("thebox", "http://thebox:11434")]
    [InlineData("192.168.4.25", "http://192.168.4.25:11434")]
    [InlineData("localhost:8080/", "http://localhost:8080")]
    [InlineData("https://ai.example.org", "https://ai.example.org:11434")]
    [InlineData("http://ai.example.org:443/ollama", "http://ai.example.org:443/ollama")]
    [InlineData("", Ollama.DefaultServer)]
    public void AddressesAreCompleted(string typed, string full) => Assert.Equal(full, Ollama.Address(typed));

    [Fact]
    public void ABadAddressSaysSo()
    {
        Assert.Throws<MediaException>(() => Ollama.Address("http://"));
        Assert.Throws<MediaException>(() => Ollama.Address("not a server!"));
    }

    /// <summary>A pretend Ollama that answers the way the real one does, streaming line by line.</summary>
    private sealed class FakeOllama : IDisposable
    {
        private readonly HttpListener _listener = new();
        public string Address { get; }
        public List<JsonObject> Requests { get; } = [];
        public Queue<string> Replies { get; } = new();
        public FakeOllama()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0); probe.Start(); var port = ((IPEndPoint)probe.LocalEndpoint).Port; probe.Stop();
            Address = $"http://127.0.0.1:{port}";
            _listener.Prefixes.Add(Address + "/"); _listener.Start();
            _ = Task.Run(async () =>
            {
                while (_listener.IsListening)
                {
                    HttpListenerContext c;
                    try { c = await _listener.GetContextAsync(); } catch { return; }
                    var path = c.Request.Url!.AbsolutePath; byte[] body;
                    if (path == "/api/tags") body = Encoding.UTF8.GetBytes("{\"models\":[{\"name\":\"qwen3:8b\",\"size\":5000},{\"name\":\"nomic-embed-text\",\"size\":200},{\"name\":\"llama3.2:3b\",\"size\":2000}]}");
                    else
                    {
                        var req = JsonNode.Parse(await new StreamReader(c.Request.InputStream).ReadToEndAsync())!.AsObject();
                        lock (Requests) Requests.Add(req);
                        if (req["model"]!.GetValue<string>() == "missing") { c.Response.StatusCode = 404; body = Encoding.UTF8.GetBytes("{\"error\":\"model 'missing' not found\"}"); }
                        else
                        {
                            var text = Replies.Count > 0 ? Replies.Dequeue() : "{}";
                            var sb = new StringBuilder();
                            foreach (var piece in text.Chunk(7)) sb.Append(new JsonObject { ["message"] = new JsonObject { ["role"] = "assistant", ["content"] = new string(piece) }, ["done"] = false }.ToJsonString()).Append('\n');
                            sb.Append("{\"message\":{\"role\":\"assistant\",\"content\":\"\"},\"done\":true}\n");
                            body = Encoding.UTF8.GetBytes(sb.ToString());
                        }
                    }
                    c.Response.ContentType = "application/json";
                    await c.Response.OutputStream.WriteAsync(body); c.Response.Close();
                }
            });
        }
        public void Dispose() => _listener.Close();
    }

    [Fact]
    public async Task SuggestionsComeFromTheServerAndOnlyWordsAreSent()
    {
        using var server = new FakeOllama();
        var ollama = new Ollama(server.Address);
        Assert.Equal(["llama3.2:3b", "qwen3:8b"], await ollama.ModelsAsync());

        server.Replies.Enqueue("not json at all"); // small models slip: the second go is used
        server.Replies.Enqueue("{\"title\":\"Create a deal\",\"summary\":\"How to add a deal.\",\"chapters\":[{\"line\":1,\"title\":\"Open deals\",\"steps\":\"Go to Deals.\"},{\"line\":3,\"title\":\"Fill it in\",\"steps\":\"Type the amount.\"}]}");
        var seen = new List<double>();
        var s = await ollama.SuggestAsync("qwen3:8b", Talk, new Request(), new SyncProgress(seen.Add));
        Assert.Equal("Create a deal", s.Title);
        Assert.Equal(["Open deals", "Fill it in"], s.Chapters.Select(c => c.Title));
        Assert.Equal(1, seen[^1]);
        Assert.Equal(2, server.Requests.Count);
        var sent = server.Requests[0];
        Assert.Equal("qwen3:8b", sent["model"]!.GetValue<string>());
        Assert.False(sent["think"]!.GetValue<bool>());
        Assert.Equal("object", sent["format"]!["type"]!.GetValue<string>());
        Assert.DoesNotContain(".mkv", sent.ToJsonString()); // words only, never files

        var gone = await Assert.ThrowsAsync<MediaException>(() => ollama.SuggestAsync("missing", Talk, new Request()));
        Assert.Contains("isn't on", gone.Message);
        await Assert.ThrowsAsync<MediaException>(() => ollama.SuggestAsync("qwen3:8b", Talk with { Events = [] }, new Request()));
    }

    [Fact]
    public async Task ANServerThatIsNotThereSaysHowToFixIt()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0); probe.Start(); var port = ((IPEndPoint)probe.LocalEndpoint).Port; probe.Stop();
        var e = await Assert.ThrowsAsync<MediaException>(() => new Ollama($"127.0.0.1:{port}").ModelsAsync());
        Assert.Contains("Couldn't reach Ollama", e.Message);
    }

    private sealed class SyncProgress(Action<double> report) : IProgress<double> { public void Report(double v) => report(v); }
}
