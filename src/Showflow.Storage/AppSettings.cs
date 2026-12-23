using System.Text.Json;

namespace Showflow.Storage;

/// <summary>Choices that belong to this computer rather than to one project.</summary>
public sealed record AppSettings
{
    public string? SpeechModel { get; init; }
    public string Language { get; init; } = "en";
    public string Words { get; init; } = "";
    /// <summary>The last microphone used; "" means recording without one.</summary>
    public string? Microphone { get; init; }
    public string? SystemAudio { get; init; }
    public int FrameRate { get; init; } = 30;
    public bool HighQuality { get; init; }
    public bool HidePointer { get; init; }
    /// <summary>Records the pointer as part of the picture instead of redrawing it.</summary>
    public bool PointerInVideo { get; init; }
    /// <summary>Notes keyboard shortcuts while recording, to show as key badges. Off unless turned on.</summary>
    public bool NoteShortcuts { get; init; }
    public bool SeenEditorTip { get; init; }
    /// <summary>The Ollama server the user chose, like http://localhost:11434. Null means the assistant is off.</summary>
    public string? AssistantServer { get; init; }
    public string? AssistantModel { get; init; }
    /// <summary>Dark, Light or System.</summary>
    public string Theme { get; init; } = "Dark";
    /// <summary>Where recordings are kept. Null means the usual place.</summary>
    public string? RecordingsFolder { get; init; }
    /// <summary>Days a recording stays in the Trash; 0 means until you empty it.</summary>
    public int TrashDays { get; init; } = 30;
    public bool CheckForUpdates { get; init; } = true;
    /// <summary>When Showflow last asked GitHub for a newer version, so it asks at most once a day.</summary>
    public DateTime? LastUpdateCheck { get; init; }
    /// <summary>A version you chose to skip: not offered again (newer ones are).</summary>
    public string? SkippedUpdate { get; init; }
    /// <summary>System, On or Off.</summary>
    public string ReduceMotion { get; init; } = "System";
    public bool HighContrast { get; init; }
    public int Countdown { get; init; } = 3;
    /// <summary>"Screen", "Window" or "Region".</summary>
    public string CaptureKind { get; init; } = "Screen";
    /// <summary>The last region drawn, as fractions of its screen; width 0 when none yet.</summary>
    /// <summary>Changed recording shortcuts, by action name ("Record", "Pause", "Region"); missing ones use the defaults, and "" turns one off.</summary>
    public Dictionary<string, string> Shortcuts { get; init; } = [];
    public bool TranscriptHintSeen { get; init; }
    /// <summary>The webcam to record, by id; empty for none.</summary>
    public string Camera { get; init; } = "";
    public Showflow.Core.CameraShape CameraShape { get; init; }
    public Showflow.Core.CameraSize CameraSize { get; init; } = Showflow.Core.CameraSize.Medium;
    public Showflow.Core.Corner CameraCorner { get; init; }
    public double AreaX { get; init; }
    public double AreaY { get; init; }
    public double AreaWidth { get; init; }
    public double AreaHeight { get; init; }
    /// <summary>Recordings list: newest, oldest, name or longest.</summary>
    public string SortBy { get; init; } = "newest";
    public bool SkipWaylandTip { get; init; }

    private static string Location => Environment.GetEnvironmentVariable("SHOWFLOW_SETTINGS") ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "Showflow", "settings.json");
    private static AppSettings? _current;
    public static AppSettings Current => _current ??= Load();

    private static AppSettings Load()
    {
        try { return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(Location)) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }
    public static void Change(Func<AppSettings, AppSettings> change)
    {
        var next = change(Current);
        if (next == _current) return;
        _current = next;
        Directory.CreateDirectory(Path.GetDirectoryName(Location)!);
        var temp = Location + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(next, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, Location, overwrite: true);
    }
}
