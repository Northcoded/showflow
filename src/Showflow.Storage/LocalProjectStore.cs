using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Showflow.Core;

namespace Showflow.Storage;

public sealed class LocalProjectStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public string RootDirectory { get; }

    public LocalProjectStore(string? rootDirectory = null)
    {
        RootDirectory = rootDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
            "Showflow", "Projects");
    }

    public string FolderOf(Guid id) => Path.Combine(RootDirectory, id.ToString("N"));
    public string? MediaPath(RecordingProject p) =>
        p.ScreenRecording is null ? null : Path.Combine(FolderOf(p.Id), Path.GetFileName(p.ScreenRecording));

    public async Task<string> SaveAsync(RecordingProject project, CancellationToken cancellationToken = default)
    {
        var folder = FolderOf(project.Id);
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "project.json");
        // A unique name, so that two overlapping saves cannot write into the same temporary file.
        var temp = Path.Combine(folder, $"project.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
            {
                await JsonSerializer.SerializeAsync(stream, project with { SchemaVersion = RecordingProject.CurrentSchema }, JsonOptions, cancellationToken);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
        return path;
    }

    public async Task<RecordingProject?> LoadAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var path = Path.Combine(FolderOf(id), "project.json");
        return File.Exists(path) ? Read(await File.ReadAllTextAsync(path, cancellationToken)) : null;
    }

    public static RecordingProject Read(string json)
    {
        var node = JsonNode.Parse(json) as JsonObject ?? throw new JsonException("Not a Showflow project.");
        var version = (int?)node["SchemaVersion"] ?? 1;
        if (version > RecordingProject.CurrentSchema)
            throw new NotSupportedException("This project was made by a newer version of Showflow.");
        if (version < 2) node.Remove("MicrophoneRecording"); // 1 -> 2: audio became tracks inside the recording file
        // 2 -> 3: captions, 3 -> 4: voiceovers. Nothing to change, but older versions must not open and then lose them.
        node["SchemaVersion"] = RecordingProject.CurrentSchema;
        return node.Deserialize<RecordingProject>(JsonOptions) ?? throw new JsonException("Empty project.");
    }

    public async Task<IReadOnlyList<RecordingProject>> ListAsync(CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(RootDirectory)) return [];
        var result = new List<RecordingProject>();
        foreach (var folder in Directory.EnumerateDirectories(RootDirectory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = Path.Combine(folder, "project.json");
            if (!File.Exists(path)) continue;
            // One unreadable project must not hide the others.
            try { result.Add(Read(await File.ReadAllTextAsync(path, cancellationToken))); }
            catch (Exception e) when (e is JsonException or IOException or NotSupportedException or InvalidOperationException or FormatException or UnauthorizedAccessException) { }
        }
        return result.OrderByDescending(p => p.CreatedAt).ToArray();
    }

    public void Delete(Guid id)
    {
        for (var attempt = 1; Directory.Exists(FolderOf(id)); attempt++)
            try { Directory.Delete(FolderOf(id), recursive: true); }
            catch (Exception e) when (attempt < 15 && (e is IOException || e is UnauthorizedAccessException)) { Thread.Sleep(100); } // a virus scanner, say, may have a file open
    }

    public async Task<RecordingProject> DuplicateAsync(RecordingProject p)
    {
        var copy = p with { Id = Guid.NewGuid(), Title = p.Title + " (copy)", CreatedAt = DateTimeOffset.UtcNow };
        Directory.CreateDirectory(FolderOf(copy.Id));
        foreach (var name in MediaFiles(p))
            await Task.Run(() => File.Copy(Path.Combine(FolderOf(p.Id), name), Path.Combine(FolderOf(copy.Id), name)));
        await SaveAsync(copy);
        return copy;
    }

    private static IEnumerable<string> Files(RecordingProject p) => new[] { p.ScreenRecording, p.CursorTrack }.Concat(p.Events.OfType<VoiceoverEvent>().Select(v => v.File))
        .OfType<string>().Select(n => Path.GetFileName(n)!).Where(n => n.Length > 0).Distinct();

    /// <summary>Deletes takes that no voiceover uses any more. Only for a project that is being closed: undo may still want them.</summary>
    public void DeleteUnusedTakes(RecordingProject p)
    {
        var used = Files(p).ToHashSet();
        if (Directory.Exists(FolderOf(p.Id)))
            foreach (var f in Directory.GetFiles(FolderOf(p.Id), "voice-*.wav").Where(f => !used.Contains(Path.GetFileName(f))))
                try { File.Delete(f); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private IEnumerable<string> MediaFiles(RecordingProject p) => Files(p).Where(n => File.Exists(Path.Combine(FolderOf(p.Id), n)));

    /// <summary>Writes everything needed to continue on another computer into one .showflow file (a zip).</summary>
    public async Task ExportPackageAsync(RecordingProject p, string destination, CancellationToken ct = default)
    {
        await SaveAsync(p, ct);
        var part = destination + ".part";
        try
        {
            await using (var file = File.Create(part))
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
                foreach (var name in MediaFiles(p).Prepend("project.json"))
                {
                    var entry = zip.CreateEntry(name, name.EndsWith(".json") ? CompressionLevel.Optimal : CompressionLevel.NoCompression);
                    await using var to = entry.Open();
                    await using var from = File.OpenRead(Path.Combine(FolderOf(p.Id), name));
                    await from.CopyToAsync(to, ct);
                }
            File.Move(part, destination, overwrite: true);
        }
        finally { File.Delete(part); }
    }

    public async Task<RecordingProject> ImportPackageAsync(string path, CancellationToken ct = default)
    {
        using var zip = ZipFile.OpenRead(path);
        var entry = zip.GetEntry("project.json") ?? throw new InvalidDataException("This is not a Showflow project file.");
        using var reader = new StreamReader(entry.Open());
        var p = Read(await reader.ReadToEndAsync(ct));
        if (Directory.Exists(FolderOf(p.Id))) p = p with { Id = Guid.NewGuid(), Title = p.Title + " (imported)" };
        Directory.CreateDirectory(FolderOf(p.Id));
        try
        {
            // Only the files the project names, and only by plain name: a package cannot write anywhere else.
            foreach (var name in Files(p))
            {
                var media = zip.GetEntry(name) ?? throw new InvalidDataException($"The package is missing {name}.");
                await using var from = media.Open();
                await using var to = File.Create(Path.Combine(FolderOf(p.Id), name));
                await from.CopyToAsync(to, ct);
            }
            await SaveAsync(p, ct);
            return p;
        }
        catch { Delete(p.Id); throw; }
    }
}
