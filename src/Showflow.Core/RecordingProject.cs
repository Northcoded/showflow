using System.Text.Json.Serialization;

namespace Showflow.Core;

public sealed record RecordingProject
{
    public int SchemaVersion { get; init; } = 1;
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Title { get; init; } = "Untitled recording";
    public string? Client { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public TimeSpan Duration { get; init; } = TimeSpan.Zero;
    // Paths are relative to this project's directory, not absolute OS paths.
    public string? ScreenRecording { get; init; }
    public string? MicrophoneRecording { get; init; }
    public List<EditorEvent> Events { get; init; } = [];
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(MarkerEvent), "marker")]
[JsonDerivedType(typeof(ZoomEvent), "zoom")]
[JsonDerivedType(typeof(AnnotationEvent), "annotation")]
[JsonDerivedType(typeof(ClickEvent), "click")]
public abstract record EditorEvent
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public TimeSpan Start { get; init; }
    public TimeSpan Duration { get; init; }
}

public sealed record MarkerEvent : EditorEvent
{
    public string Label { get; init; } = "Marker";
    public MarkerKind Kind { get; init; } = MarkerKind.Chapter;
}

public enum MarkerKind { Chapter, Emphasis, Mistake, Screenshot, Privacy }

public sealed record ZoomEvent : EditorEvent
{
    // Normalized 0..1 coordinates, portable across recording resolutions.
    public double CenterX { get; init; } = 0.5;
    public double CenterY { get; init; } = 0.5;
    public double Scale { get; init; } = 1.5;
}

public sealed record ClickEvent : EditorEvent
{
    public double X { get; init; }
    public double Y { get; init; }
    public PointerButton Button { get; init; }
}

public enum PointerButton { Left, Right, Middle }

public sealed record AnnotationEvent : EditorEvent
{
    public AnnotationShape Shape { get; init; } = AnnotationShape.Rectangle;
    public double X { get; init; }
    public double Y { get; init; }
    public double Width { get; init; }
    public double Height { get; init; }
    public string Color { get; init; } = "#F05252";
    public string? Text { get; init; }
}

public enum AnnotationShape { Rectangle, Circle, Arrow, Text, Spotlight, Blur, Step }

public interface IScreenCaptureService
{
    string PlatformName { get; }
    Task StartAsync(string outputPath, CancellationToken cancellationToken = default);
    Task StopAsync(CancellationToken cancellationToken = default);
}
