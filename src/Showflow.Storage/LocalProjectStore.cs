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
        // 2 -> 3: captions, 3 -> 4: voiceovers, 4 -> 5: keyboard shortcuts. Nothing to change, but older versions must not open and then lose them.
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

    /// <summary>Recordings in the Trash, with when they were put there and how much space they take.</summary>
    public sealed record Trashed(RecordingProject Project, DateTimeOffset DeletedAt, long Bytes);

    public string TrashDirectory => Path.Combine(RootDirectory, ".trash");
    private string TrashedFolder(Guid id) => Path.Combine(TrashDirectory, id.ToString("N"));

    /// <summary>Moves a recording to the Trash, where it can be restored until the Trash is emptied.</summary>
    public void MoveToTrash(Guid id)
    {
        if (!Directory.Exists(FolderOf(id))) return;
        Directory.CreateDirectory(TrashDirectory);
        if (Directory.Exists(TrashedFolder(id))) Directory.Delete(TrashedFolder(id), true);
        for (var attempt = 1; ; attempt++)
            try { Directory.Move(FolderOf(id), TrashedFolder(id)); break; }
            catch (Exception e) when (attempt < 15 && (e is IOException || e is UnauthorizedAccessException)) { Thread.Sleep(100); }
        File.WriteAllText(Path.Combine(TrashedFolder(id), "deleted.txt"), DateTimeOffset.UtcNow.ToString("O"));
    }

    public void Restore(Guid id)
    {
        if (!Directory.Exists(TrashedFolder(id))) return;
        if (Directory.Exists(FolderOf(id))) throw new IOException("A recording with the same name is already in your list.");
        File.Delete(Path.Combine(TrashedFolder(id), "deleted.txt"));
        Directory.Move(TrashedFolder(id), FolderOf(id));
    }

    public async Task<IReadOnlyList<Trashed>> ListTrashAsync(CancellationToken ct = default)
    {
        if (!Directory.Exists(TrashDirectory)) return [];
        var list = new List<Trashed>();
        foreach (var folder in Directory.EnumerateDirectories(TrashDirectory))
        {
            try
            {
                var p = Read(await File.ReadAllTextAsync(Path.Combine(folder, "project.json"), ct));
                var when = File.Exists(Path.Combine(folder, "deleted.txt")) && DateTimeOffset.TryParse(await File.ReadAllTextAsync(Path.Combine(folder, "deleted.txt"), ct), out var t) ? t : Directory.GetLastWriteTimeUtc(folder);
                list.Add(new(p, when, new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length)));
            }
            catch (Exception e) when (e is JsonException or IOException or NotSupportedException or InvalidOperationException or FormatException or UnauthorizedAccessException) { }
        }
        return list.OrderByDescending(t => t.DeletedAt).ToArray();
    }

    public void DeleteForGood(Guid id) => DeleteFolder(TrashedFolder(id));

    public void EmptyTrash() => DeleteFolder(TrashDirectory);

    /// <summary>Empties what has been in the Trash longer than the given number of days. 0 keeps everything.</summary>
    public async Task EmptyOlderThanAsync(int days)
    {
        if (days <= 0) return;
        foreach (var t in await ListTrashAsync())
            if (DateTimeOffset.UtcNow - t.DeletedAt > TimeSpan.FromDays(days)) DeleteForGood(t.Project.Id);
    }

    /// <summary>Space left where recordings are kept, or null when it can't be told.</summary>
    public long? FreeSpace()
    {
        try { Directory.CreateDirectory(RootDirectory); return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(RootDirectory))!).AvailableFreeSpace; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    private static void DeleteFolder(string folder)
    {
        for (var attempt = 1; Directory.Exists(folder); attempt++)
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception e) when (attempt < 15 && (e is IOException || e is UnauthorizedAccessException)) { Thread.Sleep(100); }
    }

    /// <summary>Deletes a recording straight away, without the Trash. For recordings that never really existed.</summary>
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
