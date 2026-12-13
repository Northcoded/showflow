using System.Text.Json;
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
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Showflow", "Projects");
    }

    public async Task<string> SaveAsync(RecordingProject project, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(RootDirectory);
        string folder = Path.Combine(RootDirectory, project.Id.ToString("N"));
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "project.json");
        string tempPath = Path.Combine(folder, "project.json.tmp");

        var json = JsonSerializer.Serialize(project, JsonOptions);
        await File.WriteAllTextAsync(tempPath, json, cancellationToken);
        File.Move(tempPath, path, overwrite: true);
        return path;
    }

    public async Task<RecordingProject?> LoadAsync(Guid id, CancellationToken cancellationToken = default)
    {
        string path = Path.Combine(RootDirectory, id.ToString("N"), "project.json");
        if (!File.Exists(path)) return null;
        var json = await File.ReadAllTextAsync(path, cancellationToken);
        return JsonSerializer.Deserialize<RecordingProject>(json, JsonOptions);
    }

    public async Task<IReadOnlyList<RecordingProject>> ListAsync(CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(RootDirectory)) return Array.Empty<RecordingProject>();
        var result = new List<RecordingProject>();
        foreach (var path in Directory.EnumerateFiles(RootDirectory, "project.json", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var project = JsonSerializer.Deserialize<RecordingProject>(
                    await File.ReadAllTextAsync(path, cancellationToken), JsonOptions);
                if (project is not null) result.Add(project);
            }
            catch (JsonException) { /* A broken project must not prevent other projects from loading. */ }
            catch (IOException) { /* Skip temporarily inaccessible files. */ }
        }
        return result.OrderByDescending(project => project.CreatedAt).ToArray();
    }
}
