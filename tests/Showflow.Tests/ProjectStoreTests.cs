using Xunit;
using Showflow.Core;
using Showflow.Storage;

namespace Showflow.Tests;

public class ProjectStoreTests
{
    [Fact]
    public async Task TrashKeepsRecordingsUntilEmptied()
    {
        var root = Path.Combine(Path.GetTempPath(), $"showflow-test-{Guid.NewGuid():N}");
        try
        {
            var store = new LocalProjectStore(root);
            var a = new RecordingProject { Title = "Keep" }; var b = new RecordingProject { Title = "Bin" };
            await store.SaveAsync(a); await store.SaveAsync(b);
            await File.WriteAllBytesAsync(Path.Combine(store.FolderOf(b.Id), "screen.mkv"), new byte[1000]);
            store.MoveToTrash(b.Id);
            Assert.Equal(["Keep"], (await store.ListAsync()).Select(p => p.Title));
            var trash = await store.ListTrashAsync();
            Assert.Equal("Bin", Assert.Single(trash).Project.Title);
            Assert.True(trash[0].Bytes >= 1000);
            Assert.True(DateTimeOffset.UtcNow - trash[0].DeletedAt < TimeSpan.FromMinutes(1));
            await store.EmptyOlderThanAsync(30);
            Assert.Single(await store.ListTrashAsync()); // too new to go
            store.Restore(b.Id);
            Assert.Equal(2, (await store.ListAsync()).Count);
            Assert.Empty(await store.ListTrashAsync());
            Assert.False(File.Exists(Path.Combine(store.FolderOf(b.Id), "deleted.txt")));
            store.MoveToTrash(a.Id); store.MoveToTrash(b.Id);
            File.WriteAllText(Path.Combine(store.TrashDirectory, a.Id.ToString("N"), "deleted.txt"), DateTimeOffset.UtcNow.AddDays(-31).ToString("O"));
            await store.EmptyOlderThanAsync(30);
            Assert.Equal("Bin", Assert.Single(await store.ListTrashAsync()).Project.Title);
            store.EmptyTrash();
            Assert.Empty(await store.ListTrashAsync());
            Assert.NotNull(store.FreeSpace());
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ProjectRoundTripPreservesTimelineEvents()
    {
        var root = Path.Combine(Path.GetTempPath(), $"showflow-test-{Guid.NewGuid():N}");
        try
        {
            var store = new LocalProjectStore(root);
            var project = new RecordingProject
            {
                Title = "Zoho CRM workflow",
                Events =
                [
                    new MarkerEvent { Start = TimeSpan.FromSeconds(5), Label = "Open settings" },
                    new AnnotationEvent { Start = TimeSpan.FromSeconds(7), Duration = TimeSpan.FromSeconds(3),
                        Shape = AnnotationShape.Rectangle, X = 0.2, Y = 0.3, Width = 0.4, Height = 0.2 },
                    new ZoomEvent { Start = TimeSpan.FromSeconds(9), Duration = TimeSpan.FromSeconds(2), Scale = 1.8 }
                ]
            };
            await store.SaveAsync(project);
            var loaded = await store.LoadAsync(project.Id);
            Assert.NotNull(loaded);
            Assert.Equal("Zoho CRM workflow", loaded.Title);
            Assert.IsType<MarkerEvent>(loaded.Events[0]);
            Assert.IsType<AnnotationEvent>(loaded.Events[1]);
            Assert.IsType<ZoomEvent>(loaded.Events[2]);
            Assert.Single(await store.ListAsync());
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static string Temp() => Path.Combine(Path.GetTempPath(), $"showflow-test-{Guid.NewGuid():N}");

    [Fact]
    public async Task ProjectsFromTheFirstVersionStillOpen()
    {
        var root = Temp(); var id = Guid.NewGuid(); var folder = Path.Combine(root, id.ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(folder, "project.json"), $$"""
                { "SchemaVersion": 1, "Id": "{{id}}", "Title": "Old", "Client": null, "CreatedAt": "2026-12-16T20:00:00+00:00", "Duration": "00:00:00",
                  "ScreenRecording": "screen.mp4", "MicrophoneRecording": null,
                  "Events": [ { "type": "marker", "Label": "Intro", "Kind": "Chapter", "Id": "{{Guid.NewGuid()}}", "Start": "00:00:05", "Duration": "00:00:00" } ] }
                """);
            var p = Assert.Single(await new LocalProjectStore(root).ListAsync());
            Assert.Equal((RecordingProject.CurrentSchema, "Old", "screen.mp4", ProjectState.Ready), (p.SchemaVersion, p.Title, p.ScreenRecording, p.State));
            Assert.Equal("Intro", Assert.IsType<MarkerEvent>(p.Events[0]).Label);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ABrokenOrNewerProjectDoesNotHideTheOthers()
    {
        var root = Temp(); var store = new LocalProjectStore(root);
        try
        {
            await store.SaveAsync(new RecordingProject { Title = "Good" });
            foreach (var text in new[] { "{ not json", "[]", "{\"SchemaVersion\": 99}", "{\"SchemaVersion\": \"x\"}" })
            {
                var d = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N")));
                await File.WriteAllTextAsync(Path.Combine(d.FullName, "project.json"), text);
            }
            Assert.Equal("Good", Assert.Single(await store.ListAsync()).Title);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task APackageCannotWriteOutsideItsProject()
    {
        var root = Temp(); var store = new LocalProjectStore(Path.Combine(root, "a"));
        try
        {
            var p = new RecordingProject { Title = "x", ScreenRecording = "../../evil.mkv" };
            Directory.CreateDirectory(store.FolderOf(p.Id));
            await File.WriteAllTextAsync(Path.Combine(store.FolderOf(p.Id), "evil.mkv"), "video");
            var file = Path.Combine(root, "x.showflow");
            await store.ExportPackageAsync(p, file);
            var other = new LocalProjectStore(Path.Combine(root, "b"));
            var q = await other.ImportPackageAsync(file);
            Assert.Equal(Path.Combine(other.FolderOf(q.Id), "evil.mkv"), other.MediaPath(q));
            Assert.Empty(Directory.GetFiles(root, "evil.mkv"));
            Assert.NotEqual(q.Id, (await other.ImportPackageAsync(file)).Id); // opening it twice makes a second copy
        }
        finally { Directory.Delete(root, true); }
    }
}
