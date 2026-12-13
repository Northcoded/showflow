# Showflow

**Make every walkthrough worth watching.**

Showflow is a local-first desktop screen recording and walkthrough editing application for software consultants. Windows and Linux are first-class targets, with special attention to Linux Wayland and privacy-safe screen capture.

## Status

**v0.0.1 — foundation only.** This repository contains an Avalonia application shell, recording-project models, a local JSON project store and a cross-platform CI build. **Screen recording, audio recording, timeline editing, smart zoom, markup rendering and export are not yet implemented.** No mock button is presented as functional.

## Prerequisites

- .NET 10 SDK
- Windows 11 or a modern Linux desktop (including Bazzite)

## Run

```sh
git clone https://github.com/nickmackenzie1/showflow.git
cd showflow
dotnet restore
dotnet run --project src/Showflow.App/Showflow.App.csproj
```

## Design principles

1. Record locally, keep client content private by default.
2. Keep video originals immutable; represent zooms, clicks, annotations and markers as timestamped edit metadata.
3. Use platform-specific capture services behind shared contracts: Windows Graphics Capture and Linux PipeWire/XDG Desktop Portal.
4. Share the Avalonia user interface, editing data models and export pipeline between Windows and Linux.
5. Make features visibly unavailable until they actually work.

## Roadmap

1. **0.0.1:** Desktop foundation, project models, project store, automated builds.
2. **0.0.2:** Windows and Linux screen capture proof of concept.
3. **0.0.3:** Microphone and synchronized recording.
4. **0.0.4:** Cursor events, clicks and marker feasibility (Wayland limitations considered).
5. **0.0.5:** Video playback and non-destructive timeline.
6. **0.0.6:** Smart zoom, boxes, arrows, circles, text and blur.
7. **0.0.7:** Hardware-aware MP4 export.

## Platform note

Wayland intentionally limits global input observation. Cursor-driven zoom may use available capture metadata or user-supplied markers, with manual zoom as a fallback. Showflow will not attempt to bypass Wayland security restrictions.

## License

No license has been selected yet. Copyright remains with its respective owner(s).
