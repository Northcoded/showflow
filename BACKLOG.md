# Showflow backlog

Status words, used strictly:

- **Tested**: an automatic check runs it on every change, or it was driven by hand through the real window on Linux X11.
- **Needs your hardware**: the code is there, but nobody has seen it work on a real machine of that kind yet.
- **Partial**: some of it works; the gap is named.
- **Pending**: not started.

On 17 December 2026 Nick tried poc-4 on his own Bazzite (Wayland) and Windows machines and reported that it works on both. Rows below that he did not mention one by one are marked "Works for Nick".

Last updated: 17 December 2026.

## The 15-step proof of concept

| # | Step | Linux X11 | Linux Wayland (Bazzite) | Windows |
|---|---|---|---|---|
| 1 | Download one file | Tested | Same AppImage | Tested |
| 2 | Launch | Tested | Works for Nick | Works for Nick |
| 3 | Choose a screen or window | Tested | Works for Nick | Works for Nick |
| 4 | Choose a microphone | Tested with a virtual microphone | Same code as X11 | Works for Nick |
| 5–7 | Record, stop, save automatically | Tested | Works for Nick | Tested without sound |
| 8–9 | Play and scrub in the app | Tested | Same code | Tested without a sound device |
| 10–13 | Marker, red box, its timing, zoom | Tested | Same code | Works for Nick |
| 14 | Export an MP4 with the edits | Tested: pixels, length, chapters, sound | Same code | Tested |
| 15 | Reopen and continue | Tested | Same code | Tested |

## Worth checking when convenient

- Two monitors, or scaling above 100%: is the right area recorded, and do suggested zooms land on your clicks?
- Stopping the share from the desktop's own indicator: is the recording saved and opened?
- A long recording (30 minutes or more): are sound and picture still together at the end?
- Windows: is the controls window left out of the recording?
- The AI helper with qwen3:8b on the box: connect to 192.168.4.25 (Ollama must listen on the network: OLLAMA_HOST=0.0.0.0, port 11434 open). Are the title, chapters and summary good, and how long does it take?
- Transcribing one of your own recordings with the "Accurate" model: how long does it take, and are product names right?

## 1. Recording

| Feature | State |
|---|---|
| Wayland capture through the desktop portal and PipeWire | Works for Nick; frame handling tested automatically |
| Windows Graphics Capture | Works for Nick, unless his machine used the fallback: the build server has no graphics card and refuses it. The steady-frame part behind it is tested |
| Windows GDI capture, the fallback | Tested. May show black for some graphics-card-drawn windows |
| X11 capture | Tested |
| Separate microphone and system audio tracks | Tested on Linux; Windows (WASAPI) works for Nick |
| Sound and picture in step | Partial: no drift, within about 0.1 s in measurements on a slow virtual machine |
| Pause and resume | Tested. Nothing is captured while paused |
| Timer and live markers | Tested |
| Recovery after a crash or power cut | Tested |
| Stops and saves when the disk is nearly full, the source closes, or capture fails | Partial: closing the recorded window was tested; a full disk was not |
| Mouse clicks and pointer path | X11 tested by hand; Windows needs your hardware; not possible on Wayland |
| Quality setting, 15/30/60 fps | Partial: 30 and 60 fps tested |
| Region selection | Pending. Zoom or crop afterwards for now |
| Hardware encoding while recording | Pending. Recording uses fast software encoding |
| Global shortcuts | Pending |
| Pointer position on Wayland (the portal can supply it) | Pending |

## 2. Editor

| Feature | State |
|---|---|
| Playback with sound, scrubbing, frame stepping, speed | Tested |
| Timeline with thumbnails, waveforms, markers, zoom and markup rows | Tested |
| Trim, split, cut, put back, speed per part | Tested in the engine; buttons partly tried by hand |
| Undo, redo, autosave, shortcuts | Tested |
| Cut silences | Engine tested |
| Transcript panel: cut, put back or correct the video by its words | Tested |
| Several recordings in one project, reordering parts | Pending |
| Playback runs straight across cuts | Tested: longest wait between pictures under 50 ms on a slow virtual machine |
| Instant scrubbing from small stored pictures | Tested. They are made in the background the first time a recording is opened |
| Polish: pauses, sound, zooms and transcript in one step | Tested by hand |

## 3. Camera

Manual zooms, easing, strength, duration, direct pans between overlapping zooms, following the pointer, and suggested zooms from clicks: **tested** in the engine; manual zoom also by hand. Keyframes inside one zoom: **pending** (use two overlapping zooms).

## 4. Markup

Boxes, circles, arrows, text, numbered steps, spotlight, blur, pixelate, privacy mask, click ripples, fades: **tested** (box and redactions by pixel checks, the rest by eye). Preview and export use the same renderer. Pending: pointer highlight, masks that follow moving content.

## 5. Voiceover

| Feature | State |
|---|---|
| Re-record one sentence from the transcript; computer sound carries on underneath | Tested on Linux; the Windows microphone path is the one recording uses, but has not been tried for takes |
| Trims silence, matches the loudness of the original, slows the picture when a take is longer | Trimming and timing tested; loudness not judged by ear |
| Volume, mute, noise reduction, loudness, sound shift | Partial: written, not judged by ear |
| Watching the picture while re-recording; fades; several takes to choose from | Pending |

## 6. Export

MP4, WebM, GIF, pictures, size and quality presets, embedded chapters, progress, cancel: **tested**. Graphics card encoding: **needs your hardware**; falls back to software. Captions drawn into the video, and a separate .srt file: **tested**.

## 7. Documentation

Markdown and HTML guide with a screenshot per marker, and your notes or what you said: **tested**. Pending: PDF (print the HTML for now), editing inside Showflow, AI-written text.

## 8. Local AI

| Feature | State |
|---|---|
| Speech to text on this computer (Whisper), four model sizes, nine language choices | Tested in English with the smallest model, on both packages. Other languages and sizes not yet judged |
| Word list for product and client names, with "heard = correct" fixes. The project's client name is added by itself | Tested |
| Download, choose and delete models on the main screen | Tested by hand; the download itself runs in the release check |
| Graphics card speed-up | Pending. Runs on the processor |
| AI helper on the main screen: type where your Ollama runs (this computer or another of yours), connect, click a model. Off until set up; no cloud service | Tested by hand against a stand-in server |
| Title, chapters with guide steps, and a summary from the transcript: from the transcript tab or as part of Polish. Only the words are sent. One undo; your own markers are kept and re-running replaces only its own chapters | Unit tested with a stand-in server; release check runs a real small model (qwen2.5:1.5b) |
| Summary field in Details, used at the top of the step-by-step guide | Tested |
| Long transcripts (over about 5,000 words) are shortened to fit; splitting into parts would keep more detail | Pending |
| Tidying caption wording, finding sensitive information to mask | Pending |

## 9. Project files

`.showflow` package, versioned format, migration from 0.0.1: **tested**. Captions and new takes are part of the project. Screenshots inside the package: **pending**.

## 10. Consulting

Client name and duplicating projects: **partial**. Workspaces, presets, branding, intros, watermarks, templates, history: **pending**.

## 11. Design (from the designer's canvas and handoff files)

| Piece | State |
|---|---|
| Designer's Tokens.axaml and Controls.axaml used as delivered; dark, light and match system, switching live | Done, checked by screenshots |
| Home: record panel (Screen/Window, display, microphone and computer sound with switches, frame rate, pointer, quality, Start recording with Ctrl+Shift+R, free space line, low-space warning), recordings grid (2 to 5 columns), search, client chips, sort, card menu, empty state | Done, checked by screenshots |
| Trash: Move to Trash with Undo, restore, empty for good, empty automatically after 7/30/90 days | Done, unit tested |
| Settings window: General (theme, recordings folder that moves your recordings, Trash, update check), Recording, Shortcuts (list), Speech, AI helper, Accessibility (high contrast, reduce transparency, reduce motion), Trash, About | Done, checked by screenshots |
| Glass on home and settings where the system supports it (Windows 11); solid elsewhere and in the editor | Built; needs a look on Windows 11 |
| Windows: the app draws its own title bar | Built; needs a look on Windows |
| Region recording, live microphone level, global Ctrl+Shift+R outside the app, camera bubble, taskbar and tray controls, first-run screens, guide as PDF or Word, changing shortcuts | Pending |
| Editor: 52 px top bar with client chip and Saved, 64 px tool rail, picture with play, time, speed and captions switch, timeline toolbar (Split, Cut, Marker, Add, zoom, Fit), timeline in the design's colours, 340 px side panel with Details first | Done, checked by screenshots |
| Details panel: shape, Outline / Tinted / Highlight styles (new, also in exports), colour swatches, thickness, timing with Set to playhead, fade switch; nothing selected shows title, client picker, summary and audio cards | Done; box styles unit tested |
| Client picker with search, recent clients and No client | Done |
| Transcript panel restyle, Polish / Transcribe / Export dialogs, recording bar and countdown, Linux share explainer, crash recovery dialog | Next |

## 12. Sharp zooms and the redrawn pointer

| Piece | State |
|---|---|
| Zoomed picture taken from the full-size frame and enlarged once with bicubic resampling, plus sharpening that grows with the zoom (none at 1×) | Done; unit test measures zoomed text about 30% sharper than before |
| Editor preview: once scrubbing stops, the paused frame is swapped for the full-size one, so zooms look like the export | Done |
| High quality recordings keep full colour detail (4:4:4); exports stay 4:2:0 for every player | Done, checked in the self-test |
| 4K export size for recordings smaller than 4K | Done |
| Pointer left out of the picture and redrawn: standard pointers (arrow, text, hand, wait, resize, move, not allowed…) as shapes, sharp at any zoom; others from a saved picture | Done on X11, checked in the self-test; Windows built, its self-test runs in the release check |
| Wayland: the desktop sends the pointer beside the picture (cursor metadata); falls back to the pointer in the picture when the desktop can't | Built; needs a try on Bazzite/KDE |
| Pointer options in the editor: show, size, smooth movement, hide when still, white pointer. Recording choice: Sharp / In the video / Hidden | Done |
| Pointer styles beyond black and white (themes, macOS-style, big outline), click effects on the pointer itself | Pending |
| Spring-style zoom motion, motion blur during zoom moves | Pending |

## Housekeeping

- Vulnerable `Tmds.DBus.Protocol` 0.21.2 (GHSA-xrw6-gwf8-vvr9): fixed, pinned to 0.21.3. Remove the pin when Avalonia asks for it itself.
- The EXE is not code-signed, so Windows SmartScreen may warn.
- The repository has no licence yet. Showflow ships a GPL build of FFmpeg as a separate program; see `packaging/THIRD-PARTY.md`.

## 13. Ideas taken from Cap and OpenScreen

- [x] Background and frame: wallpapers, colour, padding, corners, shadow, video shape (16:9, 1:1, 9:16, 4:5). Guide screenshots stay plain. Tested (FrameTests).
- [x] Click effects and pointer looks: the pointer dips on each click; Dark, Light and Dot looks. Tested (PointerTests).
- [x] Show keys pressed: opt-in (Settings › Recording › Keyboard). Only keys held with Ctrl, Alt or the Windows key are noted, never plain typing; AltGr is ignored so typed symbols like @ never show. Drawn as keycaps at the bottom, moved to the top while a caption shows. Keys row on the timeline; each shortcut can be edited or deleted. Windows and X11 only, since Wayland doesn't let apps see the keyboard. Tested (KeyTests). Not yet checked on a real Windows desktop.
- [x] Zooms were still blurry while playing in the editor: playback decoded 720p frames, so a 2× zoom showed 360 lines. Playback now decodes up to 1440p and draws at the size the window shows. Tested (ZoomPreviewTests, self-test).
- [ ] Zoom sharpness is limited by the recording: a 2× zoom on a 1080p screen has only 960×540 real pixels to show. Ideas: an optional sharper upscale (Lanczos via a shader), or recording above the export size.
- [x] Zoom panel says how far this recording stays pin-sharp in a 1080p video (recording height ÷ picture height; padding adds room). Tested (SharpZoomTests).
- [x] Numbered steps (from ShareX): number themselves in timeline order (delete or move one and the rest renumber), optional label in a pill beside the number that flips left near the edge, white ring so they show on any background. Older projects' stored numbers are ignored. Tested (StepTests).
- [x] On-device text finder (from ShareX's OCR): Polish › "Cover private details" reads the screen once a second and covers emails, phone numbers and card numbers (Luhn-checked) from the look before to the look after. PaddleOCR PP-OCRv4 mobile models (11 MB, Apache 2.0) through ONNX Runtime, downloaded from GitHub on first use and SHA-256 checked; nothing leaves the computer. Unchanged screens aren't read twice. Tested (TextFinderTests, PrivateScanTests, --self-test-text in CI on the packaged EXE and AppImage).
- [x] Covers follow scrolling text: sightings of the same detail at following looks make one track; one that moves is followed ten times a second by matching its picture frame to frame (half-size grey, streamed), re-anchored at every look. Covers have a path; the preview, export and dragging use it. Tested frame by frame on a fast scroll (ScrollingCoverTests), with a still-cover control.
- [x] Covers on a real scroll (Nick's test, poc-27) slipped off: wheel jumps were beyond the search, selecting text changed its colours, and misreadings split one email into two covers. Now: matched by letter outlines (not colours) with the page round it, searched half the screen up and down; followed forwards and backwards between sightings, covering both guesses where they disagree; a jump covers both places for that tenth of a second; readings a word or letter apart count as one (numbers must match exactly). Tested on a dark page with wheel jumps and a selection, frame by frame, with a limit on how often the cover grows.
- [x] Fix: a small change on screen (one new line) now counts as a change and is read again; before, an average let it through.
- [x] Find tab (Ctrl+F): searches the transcript and the text read on screen (kept in screen-text.json beside the recording, redone if the recording changes); a found line can be covered. Tested (ScreenIndexTests).
- [ ] Text finder: look more often on request; names and addresses (needs a smarter check than patterns).
- [x] Step labels in the written guide: listed under their chapter, numbered as in the screenshot, which is taken when most of them show. Steps alone make a guide. Tested (GuideStepTests).

## 14. Region, shortcut, microphone level, camera, designed screens (Dec 21)

- [x] Region recording: a third Region tab on home (as designed). Start shows a box-drawing layer on that screen: drag, move, resize, real pixel size, 1920 × 1080 (fills a 1080p video pixel for pixel, so zooms start sharp), 16:9, whole screen; Enter starts, Esc cancels; the last box is remembered. Stored as fractions of the screen, so scaling doesn't matter. X11 and GDI record just the area; Windows Graphics Capture and Wayland share the screen and it's cropped. The pointer is moved into the area. Checked on X11: the self-test records 40 % × 50 % of a 1920 × 1080 screen at 768 × 540, and a dragged 800 × 500 box recorded at 800 × 500.
- [x] Region: the red outline round what's recorded for the first 2 seconds, and the bar just outside the region (from the multiple-monitor board).
- [ ] Region on Wayland: the desktop asks which screen after the box is drawn; picking a different one crops the wrong screen.
- [x] Ctrl+Shift+R from any app: Windows RegisterHotKey, X11 key grab on the desktop (also with Caps/Num Lock). Starts recording as set on home, or finishes it. Wayland can't listen for keys, so "Showflow --toggle-recording" reaches the running Showflow (named pipe / user-only socket) and Settings › Shortcuts shows the command to paste into KDE's shortcuts. Checked on X11: the key started a recording, the command finished it.
- [x] Microphone meter on home, as designed (MicLevels board): 12 bars, green to −12 dB, amber to −3 dB, red above, peak held 1 s; "Very quiet…", "Too loud…", "Not recording the microphone." Checked on screen with the test rig's microphone. The self-test checks the meter hears the microphone (0.90 on the rig).
- [x] Recording bar as designed: glass bar, pulsing dot, time, 10-bar level, pause, mark (kept: markers make chapters), red Stop, ··· with Make small and Discard (to the Trash). Amber "<mic> is silent · Check input" after 8 s of silence. Starts bottom right of the screen being recorded, or just below/above a region. Checked on screen.
- [x] Countdown as designed (3, 5 or none in Settings › Recording; Esc cancels), on the screen being recorded. Checked on screen.
- [x] Crash recovery dialog as designed: picture, length, what was recorded, Move to Trash / Decide later / Open in editor. Checked by killing Showflow mid-recording and reopening it.
- [x] Shortcuts board: the three recording shortcuts (start/stop Ctrl+Shift+R, pause/resume Ctrl+Shift+P, draw a region and record, unset) work from any app and can be changed (click, press the keys; Esc cancels); "taken by another app" (Windows), duplicates refused, turn off, Reset all; editor keys listed; Ctrl+/ opens the page. Wayland: --toggle-recording, --pause-recording, --region-recording to paste into KDE. Checked on X11: changed the region shortcut, used it and the pause shortcut from outside Showflow.
- [ ] Editor shortcuts can't be changed yet. Linux desktops' shortcut portal (instead of pasting commands).
- [x] Camera bubble (Camera board): a fourth row on home with Shape (circle, rounded), Size (S, M, L), Corner. The webcam (DirectShow on Windows, V4L2 on Linux) is recorded as the recording's second picture on the same clock; playing and exporting read both through one FFmpeg filter so they can't drift. Editor: Details › Camera (show, shape, size, corner, "Hide it from here", "Show it large from here"), drag the bubble on the picture, a Camera row on the timeline. Guide screenshots leave it out. Checked: the self-test records a test camera, finds the bubble in the export and the export at full length; on screen the bubble shows, drags and saves.
- [ ] Camera: not tried with a real webcam yet (CI has none). On Linux the default V4L2 format may be low frame rate at high resolutions.
- [x] Designed screens: Polish (subtitle, what each fix works on, "Polish N things", time line), Export (Video / Step-by-step guide / Screenshots tabs, format tiles, size, quality, captions None / Burned in / .srt, length-size-time estimate) and Exported (Show in folder, Play, Export a guide too), Find (states, lit matches, chosen row, Cut tag), covers (found note, Solid / Blur / Pixelate, use for all, follows text), Polish toast "Covered 2 email addresses, 1 phone number · Undo all", empty transcript. Checked on screen.
- [x] Fix: Ctrl+E (shown in the Export menu) didn't open Export.
- [x] Fix: with the camera options open, Start recording was pushed out of view; it now stays at the bottom.
- [x] Transcribe window (model tiles with time for this recording or download size, Track, Language, "Use my word list (N words)"), transcript panel (header, hint with Got it, Restore on cut lines, "Cut 1 line (3.2 s)" with Undo), progress window (done steps, "Reading 2:10 of 7:48", time left, "nothing is uploaded"). Checked on screen.
- [x] Export in the background (ExportProgress board): the export window doesn't block the editor; it shows a picture, the bar, "64%" and the time left, "You can keep editing. Changes made now won’t be in this export.", Cancel export and Hide. Hide leaves "Exporting 64%" in the top bar to bring it back; choosing Export again while one runs shows it. Checked on X11: changed the background mid-export and the file came out without it.
- [x] Exported window per the board: picture and file card (KB for tiny files), Show in folder, Play, Copy file, Export a guide too, Done. Copy file on Linux owns the X clipboard itself (Avalonia 11.3 sends an empty text/uri-list on X11) and offers text/uri-list, x-special/gnome-copied-files and the path; checked with xclip. Windows uses Avalonia's file format (CF_HDROP).
- [ ] Check Copy file pastes into Dolphin on Bazzite (through XWayland) and into Explorer on Windows.
- [x] Find's Cover follows the line when the page scrolls: the same text just before and after joins one track (nearest sighting within 2 s, so the same words elsewhere don't join), followed frame by frame like the private-details covers; "Covered" checks where the cover is at the time. Test (with the text model): smooth and mouse-wheel scrolls, every frame covered; plus a pure test for joining sightings.
- [x] Region recording: a red line just outside the region through the countdown and 2 s into recording. Four thin windows, so nothing in the region is covered or blocked; a side at the screen edge is left out. Checked on X11: shown during the countdown, gone at 0:02, and no red in the recording's edges.
- [-] Live boxes and arrows while recording: talked through, not wanted for now.
- [x] Faster export. Measured on a minute of 1080p30 screen recording (2-core test machine): zoomed-in frames took 184 ms each to draw, mostly Skia's sharpening filter (90 ms) and bicubic enlarging; the sharpening is now a vector loop (same kernel, within 4/255, SharpenTests) — 70 ms. The backdrop and shadow are drawn once per export, not per frame (48 → 20 ms a frame). Frame buffers reused instead of two new 8 MB arrays a frame. Results: 20 s fully zoomed 67 → 37 s (styled), 77 → 39 s (plain); 59 s styled, no zoom 55 → 47 s. ExportBench (SHOWFLOW_BENCH=recording) times it.
- [x] Graphics-card encoding on by default for new projects (it's tested before use); if it fails partway the export is redone on the processor and the card isn't used again until restart.
- [ ] Check graphics-card export on Bazzite (VA-API) and Windows: speed, and that text looks clean at Balanced.
- [ ] Export: the bicubic enlarging (about 45 ms a zoomed frame) is now the slowest step; a faster resampler would help long zoomed videos.
- [x] Updates inside Showflow: a quiet check at most once a day (Settings › General › Check for updates, on by default), a toast "Showflow poc-43 is out · Update…", and Settings' Check now turns into "Update to poc-43…". The update window shows what's new, downloads this system's file next to the running one, checks its size and GitHub's SHA-256, puts it in place (Linux: replaces the AppImage; Windows: renames the running .exe aside, removed next start), then Restart Showflow (the new copy waits for the old to close). Refuses to restart mid-recording or mid-export. Skip this version. Development builds and copies that can't write their folder only get a link to the download page. Checked on X11 with a build calling itself poc-40: found poc-42, downloaded 114 MB, hash matched, file replaced and executable, restart started the new file with --wait-for. Tests: parsing, wrong hash changes nothing, install.
- [x] Release notes start with "What's new": the commit messages since the last release, shown in the update window.
- [ ] Try the update on Windows (renaming the running .exe) and on Bazzite (replacing the AppImage that's running).
