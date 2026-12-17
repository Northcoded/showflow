# Architecture

| Project | Job |
|---|---|
| `Showflow.Core` | The project model and pure editing logic: cuts, camera, undo. No files, no media |
| `Showflow.Storage` | Project folders, `.showflow` packages, format migration |
| `Showflow.Media` | Capture, playback, drawing, export. Runs FFmpeg as a separate program |
| `Showflow.App` | The Avalonia window, built in C# |
| `native/linux` | `showflow-capture`, a small C program for Wayland screen capture |

## Decisions worth knowing

**Every time is a time in the original recording.** Cutting or speeding up one part never moves a box away from the thing it points at. Finished-video times are only worked out on export.

**One renderer.** `Compositor` draws the camera and markup for both preview and export.

**Projects are immutable values.** Each edit makes a new one, so undo is a stack and autosave can never see a half-made change.

**Recording is one Matroska file** with picture, microphone and system sound as separate tracks. MP4 is unreadable if recording is cut off; Matroska is not. A pause ends one part and a resume starts another, so nothing is captured in between. The parts are joined without re-encoding.

**One clock.** Every input is placed on the same wall-clock origin. Sound is placed by its arrival and then by counting samples. FFmpeg's automatic compensation (`aresample=async`) must not be used for this: it replaced half a second of speech with silence.

**FFmpeg as a program, not a library.** A codec crash cannot take the window down, packaging is one file, and the same binary decodes the preview and the export. Two things hide its start-up time: the next stretch is already being decoded before a cut is reached, and dragging shows small pictures from `scrub.cache` until the exact frame arrives.

**Speech recognition runs in a second Showflow process** (`--transcribe`), so a crash in it cannot take unsaved work down. Captions are ordinary timeline events, which is why dragging, undo and cutting needed no special handling. Words recognised where the track is silent are dropped, because Whisper invents phrases in silence.

**A re-recorded sentence is an event, not an edit to the sound file.** It mutes the microphone for that stretch and plays a small WAV beside it. Takes are laid over the sound after cuts and speeds, so the new voice always plays at natural speed even where the picture is slowed to make room. Takes nobody uses are deleted when the project is closed, not before, because undo may want them.

## Interface rules

- Orange marks the one next step on a screen. Red only ever means recording. Everything around the picture is neutral grey, so that its colours are seen as they are.
- A button is on screen only if it is needed all the time. Variations are chosen after drawing, not before.
- Results are announced in a short message with **Undo** or **Show in folder**, not in a dialog.
- Icons come from Lucide: add a name to `packaging/make-icons.py` and run it.

## Capture

| System | Picture | Sound |
|---|---|---|
| Wayland | Portal and PipeWire, through the native helper and a FIFO | PulseAudio protocol, which PipeWire speaks |
| X11 | `x11grab` | The same |
| Windows | Windows Graphics Capture (`gfxcapture`), else `gdigrab` | WASAPI through named pipes |

Once the desktop has granted access, a first picture must arrive within 8 seconds; otherwise Showflow says so and, if it can reopen the same source without asking again, tries once more. It never waits for ever. The test rig's PipeWire source is one long-lived node reused for every connection, and under heavy processor load it can stop sending; real desktops create a fresh stream for every recording and every resume.

The Wayland helper asks for permission with the desktop's own dialog every time. It never tries to get around it.

## Privacy

Nothing is uploaded. The one thing ever fetched is a speech model, when asked, checked against its published SHA-256. The keyboard is never read. Mouse clicks are recorded only while recording, only on Windows and X11. Redactions never fade in or out, and tests check that no detail survives them. Opening a `.showflow` file can only write inside that project's own folder.

## Testing

`Showflow --self-test FOLDER` records the real screen, edits and exports, then checks pixels, lengths and chapters. The release workflow runs it on the finished EXE and AppImage, and publishes only if it passes. `tests/linux/with-pipewire.sh` supplies a test picture, microphone and speakers.
