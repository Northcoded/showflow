# Architecture

## Shared components

- **Showflow.App:** Avalonia desktop user interface.
- **Showflow.Core:** Persisted project and timeline event contracts. Events store normalized positions and time ranges; exports can be recreated non-destructively.
- **Showflow.Storage:** Local atomic JSON saves and project discovery.

## Planned capture adapters

- Windows: Windows Graphics Capture and WASAPI.
- Linux: XDG Desktop Portal screen selection, PipeWire capture and audio.

Capture adapters should implement `IScreenCaptureService` and deliver timestamped frames to a future shared recording pipeline. The interface is a design placeholder, not an implemented recorder.

## Editor pipeline

Source video and audio stay immutable. Cursor events, click events, zoom, blur, annotations and chapter markers are attached to project time and are composited at preview/export time. Each project keeps relative media paths to remain portable between operating systems.

## Security and reliability

Do not automatically upload client content. Do not collect global keyboard events. Respect Wayland portal permissions and fall back to explicit user annotation when compositor metadata is unavailable. Atomic JSON replacement prevents partial files on interrupted saves. Export-time redaction must be verified to cover all target frames.
