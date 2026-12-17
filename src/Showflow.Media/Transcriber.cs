using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Showflow.Core;
using Whisper.net;
using Whisper.net.LibraryLoader;

namespace Showflow.Media;

public sealed record SpeechModel(string File, string Name, int Megabytes, string About)
{
    public override string ToString() => $"{Name} ({Megabytes} MB{(IsHere ? ", ready" : " to download once")})";
    public string Location => Path.Combine(Transcriber.ModelFolder, File);
    public bool IsHere => System.IO.File.Exists(Location);
}

/// <summary>
/// Turns speech into captions on this computer, with Whisper. The only thing ever fetched is the language model,
/// once. Recognition runs in a second Showflow process, so a problem in it cannot take unsaved work down.
/// </summary>
public static class Transcriber
{
    public static readonly SpeechModel[] Models =
    [
        new("ggml-tiny.bin", "Fastest", 75, "Rough drafts"), new("ggml-base.bin", "Fast", 142, "Clear speech"), new("ggml-small.bin", "Accurate", 466, "Everyday use"), new("ggml-large-v3-turbo-q5_0.bin", "Most accurate", 548, "Best with names and accents, but slowest")
    ];
    public static readonly (string Code, string Name)[] Languages =
        [("en", "English"), ("fr", "French"), ("es", "Spanish"), ("de", "German"), ("it", "Italian"), ("pt", "Portuguese"), ("nl", "Dutch"), ("hi", "Hindi"), ("auto", "Detect it")];
    public static string ModelFolder => Environment.GetEnvironmentVariable("SHOWFLOW_MODELS") ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "Showflow", "models");

    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Busy = new();

    /// <summary>Downloads a model unless it is here. Two requests for the same one share a single download.</summary>
    public static async Task DownloadAsync(SpeechModel model, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var gate = Busy.GetOrAdd(model.File, _ => new(1, 1));
        await gate.WaitAsync(ct);
        try { if (!model.IsHere) await FetchAsync(model, progress, ct); } finally { gate.Release(); }
    }

    public static void Delete(SpeechModel model) => File.Delete(model.Location);

    /// <summary>Removes what is left of downloads that were cut off by closing Showflow.</summary>
    public static void CleanUp()
    {
        if (!Directory.Exists(ModelFolder)) return;
        foreach (var f in Directory.GetFiles(ModelFolder, "*.part").Where(f => File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddHours(-1)))
            try { File.Delete(f); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static async Task FetchAsync(SpeechModel model, IProgress<double>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(ModelFolder);
        if (new DriveInfo(Path.GetFullPath(ModelFolder)).AvailableFreeSpace < ((long)model.Megabytes + 200) << 20) throw new MediaException($"There is not enough free disk space for this {model.Megabytes} MB model.");
        var part = model.Location + "." + Guid.NewGuid().ToString("N")[..8] + ".part";
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
        try
        {
            var url = new Uri("https://huggingface.co/ggerganov/whisper.cpp/resolve/main/" + model.File);
            string? expected = null;
            HttpResponseMessage answer;
            for (var hop = 0; ; hop++)
            {
                answer = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
                // The publisher names the file's SHA-256 before handing over to its download servers.
                if (answer.Headers.TryGetValues("X-Linked-ETag", out var tags) && tags.First().Trim('"') is { Length: 64 } sha) expected ??= sha;
                if ((int)answer.StatusCode is < 300 or >= 400 || answer.Headers.Location is not { } next || hop > 5) break;
                answer.Dispose();
                url = new Uri(url, next);
                if (url.Scheme != "https") throw new MediaException("The model download was redirected somewhere unsafe.");
            }
            using (answer)
            {
                if (!answer.IsSuccessStatusCode) throw new MediaException($"The speech model could not be downloaded (error {(int)answer.StatusCode}). Try again later.");
                if (expected is null) throw new MediaException("The speech model could not be verified, so it was not downloaded.");
                var total = answer.Content.Headers.ContentLength ?? (long)model.Megabytes << 20;
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using (var from = await answer.Content.ReadAsStreamAsync(ct))
                await using (var to = File.Create(part))
                {
                    var buffer = new byte[1 << 17]; long done = 0;
                    while (await from.ReadAsync(buffer, ct) is > 0 and var n)
                    {
                        hash.AppendData(buffer, 0, n);
                        await to.WriteAsync(buffer.AsMemory(0, n), ct);
                        progress?.Report(Math.Min(1, (done += n) / (double)total));
                    }
                }
                if (!Convert.ToHexString(hash.GetHashAndReset()).Equals(expected, StringComparison.OrdinalIgnoreCase)) throw new MediaException("The speech model was damaged on the way here. Please try again.");
            }
            File.Move(part, model.Location, overwrite: true);
        }
        catch (HttpRequestException e) { throw new MediaException("The speech model could not be downloaded. Check the internet connection. " + e.Message); }
        finally { File.Delete(part); }
    }

    private sealed record Line(double? Progress = null, List<SpokenWord>? Words = null, string? Error = null);

    /// <summary>Listens to one sound track and returns captions in recording time.</summary>
    public static async Task<List<CaptionEvent>> TranscribeAsync(string file, int audioStream, SpeechModel model, string language, WordList? known = null, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var work = Directory.CreateTempSubdirectory("showflow-speech-");
        try
        {
            var sound = Path.Combine(work.FullName, "speech.f32");
            await FFmpeg.RunAsync(["-i", file, "-map", $"0:a:{audioStream}", "-af", "aresample=16000:async=1:first_pts=0", "-ac", "1", "-f", "f32le", sound], ct);
            var self = Environment.ProcessPath ?? throw new MediaException("Showflow could not start its speech helper.");
            var info = new ProcessStartInfo(self) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            if (Path.GetFileNameWithoutExtension(self).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) info.ArgumentList.Add(System.Reflection.Assembly.GetEntryAssembly()!.Location);
            foreach (var a in new[] { "--transcribe", model.Location, sound, language, known?.Prompt ?? "" }) info.ArgumentList.Add(a);
            using var child = Process.Start(info) ?? throw new MediaException("Showflow could not start its speech helper.");
            await using var kill = ct.Register(() => FFmpeg.Kill(child));
            var errors = child.StandardError.ReadToEndAsync(CancellationToken.None);
            var words = new List<SpokenWord>(); string? problem = null; var finished = false;
            while (await child.StandardOutput.ReadLineAsync(CancellationToken.None) is { } text)
            {
                if (!text.StartsWith('{')) continue;
                var line = JsonSerializer.Deserialize<Line>(text)!;
                if (line.Progress is { } v) { progress?.Report(v); finished |= v >= 1; }
                if (line.Words is { } w) words.AddRange(w);
                problem ??= line.Error;
            }
            await child.WaitForExitAsync(CancellationToken.None);
            ct.ThrowIfCancellationRequested();
            if (problem is not null) throw new MediaException("Speech recognition failed: " + problem);
            if (child.ExitCode != 0 || !finished) throw new MediaException("Speech recognition stopped unexpectedly. A smaller model may work. " + FFmpeg.Summary(await errors));
            // Whisper tends to invent a "Thank you." in silence, so words must come with sound.
            var peaks = await MediaAnalysis.WaveformAsync(file, audioStream, ct);
            return Captions.FromWords(words).Where(c => Loudest(peaks, c) > 0.008).Select(c => known is null ? c : c with { Text = known.Correct(c.Text) }).ToList();
        }
        finally { try { work.Delete(true); } catch (IOException) { } }
    }
    private static float Loudest(float[] peaks, CaptionEvent c)
    {
        float max = 0;
        for (var i = Math.Max(0, (int)(c.Start.TotalSeconds * MediaAnalysis.PeaksPerSecond)); i < peaks.Length && i <= c.End.TotalSeconds * MediaAnalysis.PeaksPerSecond; i++) max = Math.Max(max, peaks[i]);
        return max;
    }

    /// <summary>The second process: "Showflow --transcribe MODEL SOUND LANGUAGE PROMPT". Writes one JSON object per line.</summary>
    public static async Task<int> RunHelperAsync(string model, string sound, string language, string prompt)
    {
        using var output = new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true };
        void Send(Line l) { lock (output) output.WriteLine(JsonSerializer.Serialize(l)); }
        try
        {
            var inside = Path.Combine("runtimes", "win-x64"); // the layout Whisper.net searches for, below the folder of LibraryPath
            if (FFmpeg.Unpack("whisper.dll", inside) is { } library)
            {
                foreach (var part in new[] { "ggml-base-whisper.dll", "ggml-cpu-whisper.dll", "ggml-whisper.dll" }) FFmpeg.Unpack(part, inside);
                RuntimeOptions.LibraryPath = library[..^(inside.Length + "/whisper.dll".Length)] + "whisper.dll";
            }
            var bytes = await File.ReadAllBytesAsync(sound);
            var samples = MemoryMarshal.Cast<byte, float>(bytes).ToArray();
            using var factory = WhisperFactory.FromPath(model);
            var builder = factory.CreateBuilder().WithThreads(Math.Clamp(Environment.ProcessorCount - 1, 1, 8)).WithTokenTimestamps().WithProgressHandler(p => Send(new(Progress: Math.Min(0.99, p / 100.0))));
            builder = language == "auto" ? builder.WithLanguageDetection() : builder.WithLanguage(language);
            if (prompt.Length > 0) builder = builder.WithPrompt(prompt);
            await using var whisper = builder.Build();
            await foreach (var s in whisper.ProcessAsync(samples)) Send(new(Words: Words(s)));
            Send(new(Progress: 1));
            return 0;
        }
        catch (Exception e) { Send(new(Error: e.Message)); return 1; }
    }

    private static List<SpokenWord> Words(SegmentData s)
    {
        var words = new List<SpokenWord>();
        foreach (var t in s.Tokens)
        {
            var text = t.Text ?? "";
            if (text.Length == 0 || text.StartsWith("[_") || text.StartsWith("<|")) continue;
            TimeSpan from = TimeSpan.FromMilliseconds(t.Start * 10), to = TimeSpan.FromMilliseconds(t.End * 10);
            if (words.Count > 0 && !char.IsWhiteSpace(text[0])) words[^1] = new(words[^1].Text + text, words[^1].Start, to > words[^1].End ? to : words[^1].End);
            else words.Add(new(text.Trim(), from, to));
        }
        if (string.Concat(words.Select(w => w.Text)) == s.Text.Replace(" ", "") && words.Zip(words.Skip(1)).All(p => p.First.Start <= p.Second.Start)) return words;
        // Letters split between tokens (some accents, other scripts) or odd timings: share the time out by length instead.
        var plain = s.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        double total = Math.Max(1, plain.Sum(w => w.Length + 1)), at = 0; var length = s.End - s.Start;
        return plain.Select(w => { var start = s.Start + length * (at / total); at += w.Length + 1; return new SpokenWord(w, start, s.Start + length * (at / total)); }).ToList();
    }
}
