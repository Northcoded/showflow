using System.Text.Json.Serialization;

namespace Showflow.Core;

/// <summary>
/// A walkthrough. All times on events and clips are positions in the ORIGINAL recording, so cutting or
/// speeding up one part never moves an annotation away from the thing it points at.
/// Instances are immutable: every edit makes a new project, which is what undo/redo relies on.
/// </summary>
public sealed record RecordingProject
{
    public const int CurrentSchema = 5;
    public int SchemaVersion { get; init; } = CurrentSchema;
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Title { get; init; } = "Untitled recording";
    public string? Client { get; init; }
    /// <summary>A few sentences about the video, for a description or the top of the guide.</summary>
    public string? Summary { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset ModifiedAt { get; init; } = DateTimeOffset.UtcNow;
    public ProjectState State { get; init; } = ProjectState.Ready;

    public TimeSpan Duration { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public double FrameRate { get; init; }

    // Paths are relative to this project's directory, not absolute OS paths.
    public string? ScreenRecording { get; init; }
    /// <summary>Parts written so far while State is Recording; each pause starts a new part.</summary>
    public List<string> Segments { get; init; } = [];
    public string? CursorTrack { get; init; }
    public List<AudioTrack> AudioTracks { get; init; } = [];

    public List<Clip> Clips { get; init; } = [];
    public List<EditorEvent> Events { get; init; } = [];
    public bool ShowClicks { get; init; } = true;
    /// <summary>True when the pointer was left out of the picture while recording, so Showflow draws it sharp at any zoom.</summary>
    public bool PointerRedrawn { get; init; }
    /// <summary>Shows keyboard shortcuts noted while recording as key badges.</summary>
    public bool ShowKeys { get; init; } = true;
    public PointerStyle Pointer { get; init; } = new();
    /// <summary>A background around the recording, rounded corners, a shadow, and the video's shape.</summary>
    public FrameStyle Frame { get; init; } = new();
    /// <summary>The webcam, recorded as the recording's second picture; null when none was recorded.</summary>
    public CameraStyle? Camera { get; init; }
    /// <summary>How tall the pointer was on screen, in recording pixels (32 at 100% display scaling).</summary>
    public double PointerPixels { get; init; } = 32;
    /// <summary>Draws the captions into the picture, in the preview and in the exported video.</summary>
    public bool BurnCaptions { get; init; }
    public ExportSettings Export { get; init; } = new();
}

public enum ProjectState { Ready, Recording }
public enum AudioKind { Microphone, System, Other }

/// <param name="StreamIndex">Index among the audio streams of the recording file.</param>
public sealed record AudioTrack(int StreamIndex, AudioKind Kind, string Name)
{
    public double Volume { get; init; } = 1;
    public bool Muted { get; init; }
    public bool ReduceNoise { get; init; }
    public bool Normalize { get; init; }
    /// <summary>Moves the sound later (positive) or earlier (negative), to correct lip-sync by hand.</summary>
    public int OffsetMilliseconds { get; init; }
}

public sealed record Clip(TimeSpan Start, TimeSpan End)
{
    public bool Removed { get; init; }
    public double Speed { get; init; } = 1;
    [JsonIgnore] public TimeSpan Length => End - Start;
    [JsonIgnore] public TimeSpan OutputLength => Removed ? TimeSpan.Zero : Length / Speed;
}

public enum ExportFormat { Mp4, WebM, Gif }
public enum ExportQuality { Small, Balanced, High }
public sealed record ExportSettings
{
    public ExportFormat Format { get; init; } = ExportFormat.Mp4;
    public ExportQuality Quality { get; init; } = ExportQuality.Balanced;
    /// <summary>Output height, or 0 for the recording's own size.</summary>
    public int Height { get; init; }
    /// <summary>Encode on the graphics card when one works: several times faster. Falls back to the processor on its own.</summary>
    public bool HardwareEncoding { get; init; } = true;
    /// <summary>Writes a subtitle file (.srt) next to the video.</summary>
    public bool SubtitleFile { get; init; }
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(MarkerEvent), "marker")]
[JsonDerivedType(typeof(ZoomEvent), "zoom")]
[JsonDerivedType(typeof(AnnotationEvent), "annotation")]
[JsonDerivedType(typeof(ClickEvent), "click")]
[JsonDerivedType(typeof(CaptionEvent), "caption")]
[JsonDerivedType(typeof(VoiceoverEvent), "voiceover")]
[JsonDerivedType(typeof(KeyEvent), "key")]
[JsonDerivedType(typeof(CameraEvent), "camera")]
public abstract record EditorEvent
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public TimeSpan Start { get; init; }
    public TimeSpan Duration { get; init; }
    [JsonIgnore] public TimeSpan End => Start + Duration;
    public bool IsActiveAt(TimeSpan t) => t >= Start && t < End;
}

public sealed record MarkerEvent : EditorEvent
{
    public string Label { get; init; } = "Marker";
    public MarkerKind Kind { get; init; } = MarkerKind.Chapter;
    /// <summary>Text for the generated step-by-step guide.</summary>
    public string? Notes { get; init; }
    /// <summary>Added by the assistant, so writing chapters again replaces it.</summary>
    public bool Suggested { get; init; }
}
public enum MarkerKind { Chapter, Emphasis, Mistake, Screenshot, Privacy }

public sealed record ZoomEvent : EditorEvent
{
    // Normalized 0..1 coordinates, portable across recording resolutions.
    public double CenterX { get; init; } = 0.5;
    public double CenterY { get; init; } = 0.5;
    public double Scale { get; init; } = 1.5;
    public double EaseSeconds { get; init; } = 0.6;
    public bool FollowCursor { get; init; }
    public bool Automatic { get; init; }
}

/// <summary>Words spoken in this part of the recording.</summary>
public sealed record CaptionEvent : EditorEvent
{
    public string Text { get; init; } = "";
}

/// <summary>
/// A sentence spoken again. The original voice is silent for this stretch of the recording, and the new take
/// plays from its start at natural speed.
/// </summary>
public sealed record VoiceoverEvent : EditorEvent
{
    public string File { get; init; } = "";
    public TimeSpan TakeLength { get; init; }
    public double Volume { get; init; } = 1;
    /// <summary>The picture was slowed down here to give a longer take enough time.</summary>
    public bool SlowedPicture { get; init; }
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
    /// <summary>Arrows point from (X, Y) to (X + Width, Y + Height); their size may be negative.</summary>
    public double Width { get; init; }
    public double Height { get; init; }
    public string Color { get; init; } = "#F05252";
    /// <summary>Line width in pixels of a 1080-line video.</summary>
    public double Thickness { get; init; } = 6;
    public string? Text { get; init; }
    public bool Animate { get; init; } = true;
    /// <summary>For boxes and circles: an outline, an outline with a light fill, or a highlighter fill.</summary>
    public BoxStyle Style { get; init; }
    /// <summary>
    /// Where the box is over time, for one that follows something moving, such as text being scrolled. Times are in
    /// recording seconds; positions are the box's top-left corner. Between points it moves in a straight line.
    /// </summary>
    public List<PathPoint>? Path { get; init; }

    /// <summary>This box as it is at a moment: moved along its path, if it has one.</summary>
    public AnnotationEvent At(TimeSpan t)
    {
        if (Path is not { Count: > 0 } path) return this;
        var s = t.TotalSeconds;
        AnnotationEvent Place(PathPoint q) => this with { X = q.X, Y = q.Y, Width = Math.Max(Width, q.W), Height = Math.Max(Height, q.H) };
        if (s <= path[0].T) return Place(path[0]);
        if (s >= path[^1].T) return Place(path[^1]);
        var i = path.FindIndex(q => q.T > s);
        var (a, b) = (path[i - 1], path[i]);
        if (a.W > 0 || a.H > 0 || b.W > 0 || b.H > 0) // unsure on either side: cover all of both
        {
            AnnotationEvent pa = Place(a), pb = Place(b);
            double ux = Math.Min(pa.X, pb.X), uy = Math.Min(pa.Y, pb.Y);
            return this with { X = ux, Y = uy, Width = Math.Max(pa.X + pa.Width, pb.X + pb.Width) - ux, Height = Math.Max(pa.Y + pa.Height, pb.Y + pb.Height) - uy };
        }
        // A jump (a mouse-wheel scroll) happens at some moment in between, not gradually: cover both places until then.
        if (Math.Abs(b.Y - a.Y) > Height * 0.5 || Math.Abs(b.X - a.X) > Width * 0.5)
        {
            double x = Math.Min(a.X, b.X), y = Math.Min(a.Y, b.Y);
            return this with { X = x, Y = y, Width = Math.Max(a.X, b.X) + Width - x, Height = Math.Max(a.Y, b.Y) + Height - y };
        }
        var f = b.T > a.T ? (s - a.T) / (b.T - a.T) : 0;
        return this with { X = a.X + (b.X - a.X) * f, Y = a.Y + (b.Y - a.Y) * f };
    }

    /// <summary>Moved as a whole, path and all.</summary>
    public AnnotationEvent Shifted(double dx, double dy) =>
        this with { X = X + dx, Y = Y + dy, Path = Path?.Select(q => q with { X = q.X + dx, Y = q.Y + dy }).ToList() };
    [JsonIgnore] public bool IsRedaction => Shape is AnnotationShape.Blur or AnnotationShape.Pixelate or AnnotationShape.Mask;
}
/// <summary>
/// A keyboard shortcut pressed while recording, like "Ctrl+S", shown as key badges. Only shortcuts that use
/// Ctrl, Alt or the Windows/Super key are ever noted, never ordinary typing.
/// </summary>
public sealed record KeyEvent : EditorEvent
{
    public string Keys { get; init; } = "";
    public KeyEvent() => Duration = TimeSpan.FromSeconds(1.4);
}

public enum BoxStyle { Outline, Tinted, Highlight }
/// <summary>A box's place at a moment. W and H, when set, make it larger there: where following it was unsure, it covers both guesses.</summary>
public enum CameraShape { Circle, Rounded }
public enum CameraSize { Small, Medium, Large }
public enum Corner { BottomRight, BottomLeft, TopRight, TopLeft }

/// <summary>
/// How the webcam bubble looks. It's recorded separately, so all of this can change afterwards. X and Y, when set,
/// place its centre (0–1 of the picture) where it was dragged; otherwise it sits in <see cref="Corner"/>.
/// </summary>
public sealed record CameraStyle
{
    public bool Show { get; init; } = true;
    public CameraShape Shape { get; init; } = CameraShape.Circle;
    public CameraSize Size { get; init; } = CameraSize.Medium;
    public Corner Corner { get; init; } = Corner.BottomRight;
    public double? X { get; init; }
    public double? Y { get; init; }
    /// <summary>The camera picture's width ÷ height.</summary>
    public double Aspect { get; init; } = 16 / 9.0;
    /// <summary>The bubble's height as a share of the picture's height.</summary>
    public static double HeightOf(CameraSize s) => s switch { CameraSize.Small => 0.18, CameraSize.Large => 0.34, _ => 0.25 };
}

/// <summary>A stretch of the timeline where the camera bubble is hidden, or shown larger.</summary>
public sealed record CameraEvent : EditorEvent
{
    public bool Hidden { get; init; } = true;
    /// <summary>When not hidden: the size for this stretch.</summary>
    public CameraSize Size { get; init; } = CameraSize.Large;
}

public sealed record PathPoint(double T, double X, double Y, double W = 0, double H = 0);

/// <summary>Numbered steps count themselves in timeline order, so deleting or moving one renumbers the rest.</summary>
public static class Steps
{
    public static int Number(IEnumerable<EditorEvent> events, AnnotationEvent step)
    {
        var n = 1;
        foreach (var e in events)
            if (e is AnnotationEvent { Shape: AnnotationShape.Step } other && other.Id != step.Id &&
                (other.Start < step.Start || other.Start == step.Start && (other.X < step.X || other.X == step.X && other.Id.CompareTo(step.Id) < 0))) n++;
        return n;
    }

    /// <summary>A step's own words, shown beside its number. Older projects stored the number itself here.</summary>
    public static string? Label(AnnotationEvent step) =>
        string.IsNullOrWhiteSpace(step.Text) || step.Text.Trim().All(char.IsDigit) ? null : step.Text.Trim();
}

public enum AnnotationShape { Rectangle, Circle, Arrow, Text, Spotlight, Blur, Step, Pixelate, Mask }

/// <summary>Pointer position, normalized to the recorded area.</summary>
/// <summary>
/// Where the pointer was. <see cref="Shape"/>: 0 is the ordinary arrow, a <see cref="PointerKind"/> value for the
/// other standard pointers, 100 and above a picture saved with the recording, and -1 when the pointer was hidden.
/// </summary>
public readonly record struct CursorSample(double T, double X, double Y, int Shape = 0);

/// <summary>The standard pointers, drawn by Showflow at any size.</summary>
public enum PointerKind { Arrow = 0, Text = 1, Hand = 2, Wait = 3, Crosshair = 4, ResizeHorizontal = 5, ResizeVertical = 6, ResizeDiagonal = 7, ResizeOtherDiagonal = 8, Move = 9, NotAllowed = 10, Busy = 11 }

public enum Backdrop { None, Wallpaper, Color }
/// <summary>The finished video's shape. Auto keeps the recording's own.</summary>
public enum AspectRatio { Auto, Wide, Square, Tall, Portrait }

/// <summary>The recording set on a background, as a card with rounded corners and a soft shadow.</summary>
public sealed record FrameStyle
{
    public Backdrop Backdrop { get; init; }
    /// <summary>One of the built-in wallpapers (see Framing.Wallpapers).</summary>
    public int Wallpaper { get; init; }
    public string Color { get; init; } = "#1E1E22";
    /// <summary>Space around the recording, as a share of the video's height.</summary>
    public double Padding { get; init; } = 0.06;
    /// <summary>Corner rounding, as a share of the video's height.</summary>
    public double Corners { get; init; } = 0.014;
    public bool Shadow { get; init; } = true;
    public AspectRatio Aspect { get; init; }
    public bool IsPlain => Backdrop == Backdrop.None && Aspect == AspectRatio.Auto;
}

/// <summary>How a redrawn pointer looks in the finished video.</summary>
public sealed record PointerStyle
{
    public bool Show { get; init; } = true;
    /// <summary>1 is the size it was on screen.</summary>
    public double Size { get; init; } = 1;
    /// <summary>Glides instead of copying every small shake of the hand.</summary>
    public bool Smooth { get; init; } = true;
    public bool HideWhenStill { get; init; }
    /// <summary>Dark (black with a white edge), Light (white with a dark edge), or Dot (a soft circle, for tutorials).</summary>
    public PointerLook Look { get; init; }
    /// <summary>The pointer dips briefly on each click, so clicks can be seen without a sound.</summary>
    public bool PressEffect { get; init; } = true;
}
public enum PointerLook { Dark, Light, Dot }
