# Showflow

**Make every walkthrough worth watching.**

Record your screen, mark it up, zoom in, cut the mistakes and export, in one private desktop application for Windows and Linux. Nothing is uploaded and nothing else needs installing. The only download is the speech model, once, if you use transcription.

**Status: working proof of concept.** [BACKLOG.md](BACKLOG.md) says exactly what is tested, what still needs trying on real hardware, and what is missing.

## Get it

Download `Showflow.exe` or `Showflow.AppImage` from the newest [release](https://github.com/nickmackenzie1/showflow/releases). On Linux, make the file executable first.

## Use it

1. Press the round button. Showflow remembers which screen sound and microphone you used. On Wayland your desktop asks what to share.
2. Use the small bar to pause, mark a moment, or finish. The recording is saved and opened.
3. Press **Polish**. It cuts long pauses, improves the sound, zooms in on your clicks and writes a transcript. One undo brings everything back.
4. To point something out, pick a tool on the left and drag on the picture. Drag its ends on the timeline to set when it shows.
5. In the **Transcript**, correct the words, cut a sentence out, or say it again.
6. **Export** a video, a step-by-step guide, a picture or the project file.

Speech models and the word list for product and client names are at the top right of the main screen.

| Key | Action | Key | Action |
|---|---|---|---|
| Space | Play or pause | S | Split |
| ← → | One frame (Shift: one second) | I / O | Cut everything before / after |
| M | Add marker | Delete | Delete, cut, or put back |
| Ctrl+Z / Ctrl+Y | Undo / redo | Esc | Deselect |
| 1 to 7 | Pick a tool | Ctrl+wheel | Zoom the timeline |

Recordings are in `%LOCALAPPDATA%\Showflow\Projects` or `~/.local/share/Showflow/Projects`.

## Build it

You need the .NET 10 SDK, and FFmpeg on your PATH while developing.

```sh
dotnet run --project src/Showflow.App
dotnet test tests/Showflow.Tests
native/linux/build.sh src/Showflow.App/bin/Debug/net10.0/showflow-capture   # Wayland capture
dotnet run --project src/Showflow.App -- --self-test /tmp/showflow-test     # records this screen and checks an export
```

How it fits together: [docs/architecture.md](docs/architecture.md).

## Licence

None chosen yet; copyright remains with its owner. Bundled software is listed in [packaging/THIRD-PARTY.md](packaging/THIRD-PARTY.md).
