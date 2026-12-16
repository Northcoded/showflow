using Xunit;
using Showflow.Core;
using Showflow.Storage;

namespace Showflow.Tests;

public class ProjectStoreTests
{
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
}
