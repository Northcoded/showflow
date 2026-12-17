# Showflow

**Make every walkthrough worth watching.**

Record your screen, mark it up, zoom in, cut the mistakes and export, in one private desktop application for Windows and Linux. Nothing is uploaded and nothing else needs installing. The only download is the speech model, once, if you use transcription.

**Status: working proof of concept.** [BACKLOG.md](BACKLOG.md) says exactly what is tested, what still needs trying on real hardware, and what is missing.

## Get it

Download `Showflow.exe` or `Showflow.AppImage` from the newest [release](https://github.com/nickmackenzie1/showflow/releases). On Linux, make the file executable first.

## Use it

1. Choose what to record, a microphone and, if you like, the computer's sound. Press **Start recording**. On Wayland your desktop asks what to share.
2. Use the small window to pause, add markers or stop. The recording is saved and opened.
3. Choose **Box** (or another tool) and drag on the picture. Drag its ends on the timeline to set when it appears.
4. Choose **Zoom** and drag around the part to enlarge.
5. **Transcribe** turns what you said into text, on your own computer. In the **Transcript** panel you can correct it, cut a sentence out of the video, or press **Re-record** to say it again. Speech models and the word list for product and client names are on the main screen.
6. **Export video**, or **Make guide** for step-by-step instructions with a picture per marker.

| Key | Action | Key | Action |
|---|---|---|---|
| Space | Play or pause | S | Split |
| ← → | One frame (Shift: one second) | I / O | Cut everything before / after |
| M | Add marker | Delete | Delete, cut, or put back |
| Ctrl+Z / Ctrl+Y | Undo / redo | Esc | Deselect |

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
