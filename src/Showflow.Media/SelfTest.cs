using Showflow.Core;
using Showflow.Media.Capture;
using Showflow.Media.Playback;
using Showflow.Storage;
using SkiaSharp;

namespace Showflow.Media;

/// <summary>
/// "Showflow --self-test": records this computer's screen for a few seconds and takes the result all the way to
/// an exported video, checking actual pixels. The release workflow runs it on the packaged EXE and AppImage.
/// </summary>
public static class SelfTest
{
    public static async Task<int> RunAsync(string folder, bool requireAudio)
    {
        Directory.CreateDirectory(folder);
        var log = new StringWriter();
        var failures = 0;
        void Say(string s) { Console.WriteLine(s); log.WriteLine(s); }
        void Check(bool ok, string what) { Say($"{(ok ? "PASS" : "FAIL")}  {what}"); if (!ok) failures++; }
        try
        {
            Say((await FFmpeg.DescribeAsync("-version")).Split('\n')[0] + " at " + FFmpeg.Executable);
            var store = new LocalProjectStore(Path.Combine(folder, "projects"));
            var sources = CaptureSources.List();
            foreach (var x in sources) Say($"      source: {x.Kind} {x.Name}");
            IReadOnlyList<AudioDevice> audio = [];
            try { audio = await CaptureSources.ListAudioAsync(); } catch (Exception e) { Say("      no audio devices: " + e.Message); }
            foreach (var x in audio) Say($"      audio: {x.Id} | {x.Name}{(x.IsDefault ? " (default)" : "")}{(x.IsSystemAudio ? " [system]" : "")}");
            Check(AudioOutput.LibraryFound, "the sound playback library is included");
            Check(sources.Count > 0, "a screen can be chosen");
            var mic = audio.FirstOrDefault(a => a is { IsSystemAudio: false, IsDefault: true }) ?? audio.FirstOrDefault(a => !a.IsSystemAudio);
            var system = audio.FirstOrDefault(a => a is { IsSystemAudio: true, IsDefault: true });
            if (requireAudio) Check(mic is not null && system is not null, "a microphone and system audio can be chosen");

            using var recorder = new Recorder(store);
            recorder.Interrupted += (_, why) => Say("      INTERRUPTED: " + why);
            await recorder.StartAsync(new RecordingOptions(sources.First(x => x.Kind == SourceKind.Monitor)) { Microphone = mic, SystemAudio = system });
            Say("      capture method: " + recorder.Backend);
            if (recorder.FallbackReason is { } reason)
            {
                Say("      not used: " + reason);
                Say(await FFmpeg.DescribeAsync("-h", "filter=gfxcapture"));
            }
            await Task.Delay(2500);
            recorder.AddMarker("Open the settings");
            await recorder.PauseAsync();
            var paused = recorder.Elapsed;
            await Task.Delay(1500);
            Check(recorder.Elapsed == paused, "the timer stands still while paused");
            await recorder.ResumeAsync();
            await Task.Delay(3000);
            var elapsed = recorder.Elapsed;
            var p = await recorder.StopAsync();
            var media = store.MediaPath(p)!;
            Say($"      recorded {p.Width}x{p.Height} at {p.FrameRate} fps, {p.Duration.TotalSeconds:0.00} s, {p.AudioTracks.Count} sound tracks");
            if (recorder.FallbackReason is { } retried) Say("      note: " + retried);
            Check(p.Duration.TotalSeconds > 4 && Math.Abs((p.Duration - elapsed).TotalSeconds) < 1, $"length matches the timer ({elapsed.TotalSeconds:0.00} s)");
            Check(p.AudioTracks.Count == (mic is null ? 0 : 1) + (system is null ? 0 : 1), "each sound source has its own track");
            if (mic is not null)
            {
                // The level meter hears the microphone (the test rig plays a tone into it).
                using var level = new MicLevel(mic);
                double loudest = 0;
                for (var i = 0; i < 30; i++) { await Task.Delay(100); loudest = Math.Max(loudest, level.Current); }
                Say($"      microphone level {loudest:0.00}");
                Check(loudest > MicLevel.Silence * 2, "the level meter hears the microphone");
            }
            if (CursorTracker.CanRedraw)
            {
                // The pointer is left out of the picture and drawn by Showflow, sharp at any zoom.
                var track = File.Exists(Path.Combine(store.FolderOf(p.Id), "cursor.json")) ? System.Text.Json.JsonSerializer.Deserialize<List<CursorSample>>(File.ReadAllText(Path.Combine(store.FolderOf(p.Id), "cursor.json"))) : null;
                Say($"      pointer: {track?.Count ?? 0} positions, shapes {string.Join(", ", track?.Select(c => c.Shape).Distinct() ?? [])}, {p.PointerPixels} px");
                Check(p.PointerRedrawn && track is { Count: > 0 }, "the pointer is recorded beside the picture, to be redrawn");
                if (track is { Count: > 0 } && track[^1].Shape >= 0)
                {
                    var last = track[^1];
                    var at = TimeSpan.FromSeconds(last.T + 0.2);
                    using var with = SkiaSharp.SKBitmap.Decode(await Exporter.ScreenshotAsync(p with { Pointer = new PointerStyle { Smooth = false } }, media, track, at));
                    using var without = SkiaSharp.SKBitmap.Decode(await Exporter.ScreenshotAsync(p with { Pointer = new PointerStyle { Show = false } }, media, track, at));
                    int px = (int)(last.X * with.Width), py = (int)(last.Y * with.Height), changed = 0, elsewhere = 0;
                    for (var y = 0; y < with.Height; y += 2) for (var x = 0; x < with.Width; x += 2)
                        if (with.GetPixel(x, y) != without.GetPixel(x, y)) { if (Math.Abs(x - px) < 40 && Math.Abs(y - py) < 40) changed++; else elsewhere++; }
                    Check(changed > 8 && elsewhere == 0, $"the redrawn pointer is in the exported picture, where it was ({changed} pixels changed at {px},{py}, {elsewhere} elsewhere)");
                }
            }
            foreach (var t in p.AudioTracks)
            {
                var peaks = await MediaAnalysis.WaveformAsync(media, t.StreamIndex);
                Check(Math.Abs(peaks.Length / (double)MediaAnalysis.PeaksPerSecond - p.Duration.TotalSeconds) < 0.4, $"“{t.Name}” is as long as the picture ({peaks.Length / (double)MediaAnalysis.PeaksPerSecond:0.00} s)");
                // The test sound is continuous. Each part may begin with a moment of silence while the device opens.
                if (requireAudio) Check(peaks.Skip(25).Count(x => x < 0.02) < 25, $"“{t.Name}” has no missing sound ({peaks.Skip(25).Count(x => x < 0.02) * 20} ms quiet)");
                if (requireAudio) Check(peaks.Skip(50).Count(x => x > 0.05) > peaks.Length / 2, $"“{t.Name}” is not silent");
            }

            // High quality keeps full colour detail in the recording; the exported video is still the kind every player opens.
            using (var sharp = new Recorder(store) { TestSource = "testsrc2=s=640x360:r=30,realtime" })
            {
                await sharp.StartAsync(new RecordingOptions(sources[0]) { HighQuality = true });
                await Task.Delay(1500);
                var q = await sharp.StopAsync();
                var recorded = await FFmpeg.DescribeAsync("-i", store.MediaPath(q)!);
                var hq = Path.Combine(folder, "high-quality.mp4");
                await Exporter.ExportAsync(q, store.MediaPath(q)!, null, hq);
                var exported = await FFmpeg.DescribeAsync("-i", hq);
                Check(recorded.Contains("yuv444p") && exported.Contains("yuv420p"), "High quality records full colour detail and exports a video any player opens");
                store.Delete(q.Id);
            }

            // A region: only that part of the real screen is recorded, at full detail.
            if (sources.FirstOrDefault(x => x.Kind == SourceKind.Monitor) is { } screen)
                using (var part = new Recorder(store))
                {
                    var area = new AreaRect(0.5, 0.25, 0.4, 0.5);
                    await part.StartAsync(new RecordingOptions(screen) { Area = area });
                    await Task.Delay(1500);
                    var q = await part.StopAsync();
                    Say($"      region {q.Width}×{q.Height} of {p.Width}×{p.Height} ({part.Backend})");
                    Check(Math.Abs(q.Width - p.Width * 0.4) <= 2 && Math.Abs(q.Height - p.Height * 0.5) <= 2, "a region records only that part of the screen, at full size");
                    store.Delete(q.Id);
                }

            // A camera (a moving test picture standing in for a webcam): recorded beside the screen, drawn as a bubble.
            if (sources.FirstOrDefault(x => x.Kind == SourceKind.Monitor) is { } screen2)
                using (var cam = new Recorder(store))
                {
                    await cam.StartAsync(new RecordingOptions(screen2) { Camera = new CameraDevice("test:", "Test camera") });
                    await Task.Delay(2500);
                    var q = await cam.StopAsync();
                    Say($"      camera: {(q.Camera is null ? "none" : $"aspect {q.Camera.Aspect:0.00}")}, {q.Duration.TotalSeconds:0.0} s");
                    Check(q.Camera is not null && Math.Abs(q.Camera.Aspect - 4 / 3.0) < 0.02, "the camera is recorded beside the screen");
                    if (q.Camera is not null)
                    {
                        var png = await Exporter.ScreenshotAsync(q, store.MediaPath(q)!, null, TimeSpan.FromSeconds(1));
                        using var shot = SKBitmap.Decode(png);
                        var spot = CameraFeed.Place(q, 0, 0, shot.Width, shot.Height, TimeSpan.FromSeconds(1))!.Value;
                        // testsrc2 is brightly coloured; the screen behind the bubble here is not.
                        var colourful = 0;
                        for (var y = (int)spot.Top + 4; y < spot.Bottom - 4; y += 3)
                            for (var x = (int)spot.Left + 4; x < spot.Right - 4; x += 3)
                            { var c = shot.GetPixel(x, y); if (Math.Max(c.Red, Math.Max(c.Green, c.Blue)) - Math.Min(c.Red, Math.Min(c.Green, c.Blue)) > 80) colourful++; }
                        Say($"      bubble at {spot.Left:0},{spot.Top:0} {spot.Width:0} px, {colourful} colourful samples");
                        Check(colourful > 100, "the camera bubble shows in the exported picture");
                        var hidden = q with { Events = [.. q.Events, new CameraEvent { Start = TimeSpan.Zero, Duration = q.Duration }] };
                        Check(CameraFeed.Place(hidden, 0, 0, 1920, 1080, TimeSpan.FromSeconds(1)) is null, "the bubble can be hidden for a stretch");
                        var clip = Path.Combine(folder, "camera.mp4");
                        await Exporter.ExportAsync(q, store.MediaPath(q)!, null, clip);
                        var camInfo = await FFmpeg.ProbeAsync(clip);
                        Check(camInfo.HasVideo && Math.Abs((camInfo.Duration - q.Duration).TotalSeconds) < 0.5, "a recording with a camera exports at full length");
                    }
                    store.Delete(q.Id);
                }

            // A nearly still screen: one new frame every four seconds must still give a full-length, steady video.
            using (var still = new Recorder(store) { TestSource = "color=c=red:s=641x361:r=1/4,realtime" })
            {
                await still.StartAsync(new RecordingOptions(sources[0]) { Microphone = mic });
                await Task.Delay(2500);
                var expected = still.Elapsed; var q = await still.StopAsync();
                var frames = System.Text.RegularExpressions.Regex.Match(await FFmpeg.DescribeAsync("-i", store.MediaPath(q)!, "-map", "0:v", "-f", "null", "-"), @"frame=\s*(\d+)(?!.*frame=)", System.Text.RegularExpressions.RegexOptions.Singleline).Groups[1].Value;
                Check(q.Width == 640 && Math.Abs(int.Parse(frames) / 30.0 - expected.TotalSeconds) < 0.7, $"a still screen records at full length ({frames} frames for {expected.TotalSeconds:0.00} s)");
                store.Delete(q.Id);
            }

            // A sentence spoken again: a 440 Hz "voice" with two seconds replaced by a three-second 1000 Hz "take".
            {
                var voice = new RecordingProject { Title = "Retake", ScreenRecording = "recording.mkv" };
                Directory.CreateDirectory(store.FolderOf(voice.Id));
                var file = store.MediaPath(voice)!; var take = Path.Combine(store.FolderOf(voice.Id), "voice-test.wav");
                await FFmpeg.RunAsync(["-y", "-f", "lavfi", "-i", "testsrc=s=320x180:r=30:d=8", "-f", "lavfi", "-i", "sine=f=440:r=48000:d=8", "-c:v", "libx264", "-c:a", "pcm_s16le", "-metadata:s:a:0", "title=Microphone", file]);
                await FFmpeg.RunAsync(["-y", "-f", "lavfi", "-i", "sine=f=1000:r=48000:d=3", "-af", "adelay=600:all=1,apad=pad_dur=0.7", take]);
                var length = await VoiceRecorder.TrimAsync(take);
                Check(Math.Abs(length.TotalSeconds - 3.26) < 0.1, $"silence around a take is trimmed ({length.TotalSeconds:0.00} s)");
                voice = await Recorder.DescribeRecordingAsync(voice, file);
                voice = Voiceovers.Add(voice, new VoiceoverEvent { Start = TimeSpan.FromSeconds(2), Duration = TimeSpan.FromSeconds(2), File = "voice-test.wav", TakeLength = length });
                var result = Path.Combine(folder, "retake.mp4");
                await Exporter.ExportAsync(voice, file, null, result);
                async Task<int> Pitch(double at)
                {
                    var pcm = await FFmpeg.RunAsync(["-ss", FFmpeg.N(at), "-i", result, "-t", "0.5", "-ac", "1", "-ar", "16000", "-f", "s16le", "pipe:1"]);
                    var crossings = 0; for (var i = 2; i + 1 < pcm.Length; i += 2) if (BitConverter.ToInt16(pcm, i - 2) < 0 && BitConverter.ToInt16(pcm, i) >= 0) crossings++;
                    return crossings * 2;
                }
                int before1 = await Pitch(1.2), during = await Pitch(2.5), late = await Pitch(4.5), after = await Pitch(5.8);
                Check(Math.Abs(before1 - 440) < 15 && Math.Abs(during - 1000) < 30 && Math.Abs(late - 1000) < 30 && Math.Abs(after - 440) < 15, $"a new take replaces the old voice and nothing else ({before1}, {during}, {late}, {after} Hz)");
                var info2 = await FFmpeg.ProbeAsync(result);
                Check(Math.Abs(info2.Duration.TotalSeconds - 6 - length.TotalSeconds) < 0.15, $"the picture waits for a longer take ({info2.Duration.TotalSeconds:0.00} s)");
                await using (var player = new PreviewPlayer(voice, file))
                {
                    string? failed = null; player.Failed += m => failed = m;
                    await player.SeekAsync(TimeSpan.FromSeconds(3)); player.Play(); await Task.Delay(1500); await player.PauseAsync();
                    Check(failed is null && player.Position.TotalSeconds is > 3.2 and < 4.4, $"a new take plays from its middle (reached {player.Position.TotalSeconds:0.00} s)");
                }
                if (mic is not null)
                {
                    var spoken = Path.Combine(store.FolderOf(voice.Id), "voice-mic.wav");
                    var one = await VoiceRecorder.StartAsync(mic, spoken);
                    await Task.Delay(1500); var level = one.Level; var heard = await one.StopAsync();
                    Check(level > 0.05 && heard.TotalSeconds is > 1.3 and < 2.6, $"a take is recorded from the microphone ({heard.TotalSeconds:0.00} s)");
                }
                var kept = voice with { Events = [] };
                store.DeleteUnusedTakes(voice); Check(File.Exists(take), "a take in use is kept");
                store.DeleteUnusedTakes(kept); Check(!File.Exists(take), "takes nobody uses are deleted");
                store.Delete(voice.Id);
            }

            // A power cut: the files as they are in the middle of a recording, without any of the normal ending.
            await recorder.StartAsync(new RecordingOptions(sources.First(x => x.Kind == SourceKind.Monitor)) { Microphone = mic });
            await Task.Delay(4000);
            var live = (await store.ListAsync()).First(x => x.State == ProjectState.Recording);
            Check((await Recorder.RecoverAsync(store)).Count == 0, "a recording in progress is left alone by recovery");
            var crashed = new LocalProjectStore(Path.Combine(folder, "crashed"));
            Directory.CreateDirectory(crashed.FolderOf(live.Id));
            foreach (var f in Directory.GetFiles(store.FolderOf(live.Id)).Where(f => !f.EndsWith(".lock"))) File.Copy(f, Path.Combine(crashed.FolderOf(live.Id), Path.GetFileName(f)));
            store.Delete((await recorder.StopAsync()).Id);
            var recovered = await Recorder.RecoverAsync(crashed);
            Check(recovered is [{ Error: null }] && recovered[0].Project.Duration.TotalSeconds > 2, $"an interrupted recording is recovered ({(recovered.Count > 0 ? recovered[0].Project.Duration.TotalSeconds : 0):0.0} s of about 4)");

            // Steps 8-9: play and scrub.
            await using (var player = new PreviewPlayer(p, media))
            {
                var times = new List<TimeSpan>();
                var heights = new List<int>();
                player.FrameReady += f => { lock (times) { times.Add(f.Time); heights.Add(f.Height); } };
                player.Play(); await Task.Delay(2200); await player.PauseAsync();
                var at = player.Position.TotalSeconds;
                Check(at is > 1.2 and < 2.4 && times.Count > 25, $"plays in the app ({times.Count} frames, reached {at:0.00} s{(player.HasSound ? "" : ", no sound device")})");
                times.Clear();
                await player.SeekAsync(TimeSpan.FromSeconds(3)); await Task.Delay(1500);
                // A quick frame first, then, for recordings bigger than the preview, the same moment at full size.
                var full = p.Height > 720;
                Check(times.Count == (full ? 2 : 1) && times.All(t => t == TimeSpan.FromSeconds(3)) && (!full || heights[^1] == Math.Min(2160, p.Height)), $"scrubs to a chosen moment ({times.Count} frames, {string.Join("/", heights)} high)");
            }

            // Smoothness: playing across three cuts must not stall, and a scrub picture must be there almost at once.
            {
                var cuts = p; foreach (var at in new[] { 0.8, 1.6, 2.4 }) cuts = Timeline.RemoveRange(cuts, TimeSpan.FromSeconds(at), TimeSpan.FromSeconds(at + 0.3));
                await using var player = new PreviewPlayer(cuts, media);
                var clock = System.Diagnostics.Stopwatch.StartNew(); double last = 0, worst = 0; var shown = 0; var wrong = 0;
                player.FrameReady += f =>
                {
                    var now = clock.Elapsed.TotalSeconds; if (shown++ > 0) worst = Math.Max(worst, now - last); last = now;
                    if (Timeline.IsRemoved(cuts, f.Time)) wrong++;
                };
                player.Play(); await Task.Delay(3600); await player.PauseAsync();
                Check(worst < 0.2 && shown > 40 && wrong == 0, $"plays straight across cuts (longest wait between pictures {worst * 1000:0} ms, {shown} pictures, {wrong} from cut parts)");
                var cache = await ScrubCache.OpenAsync(media, CancellationToken.None);
                cache.Nearest(TimeSpan.FromSeconds(1));
                clock.Restart(); for (var i = 0; i < 20; i++) cache.Nearest(TimeSpan.FromSeconds(i * 0.2));
                Check(Math.Abs(cache.Count / 10.0 - p.Duration.TotalSeconds) < 0.5 && clock.Elapsed.TotalMilliseconds / 20 < 40, $"scrubbing shows a picture in {clock.Elapsed.TotalMilliseconds / 20:0.0} ms ({cache.Count} pictures)");
            }

            // Steps 10-13: marker, red box from 1 s to 2 s, a privacy mask, a zoom, and one cut.
            TimeSpan S(double x) => TimeSpan.FromSeconds(x);
            var box = new AnnotationEvent { Start = S(1), Duration = S(1), X = 0.25, Y = 0.25, Width = 0.5, Height = 0.5, Color = "#FF0000", Thickness = 20, Animate = false };
            p = p with { Events = [.. p.Events, new MarkerEvent { Start = S(1.5), Label = "Second; step = #2" }, box,
                new AnnotationEvent { Shape = AnnotationShape.Mask, Start = S(0), Duration = S(1), X = 0, Y = 0, Width = 0.2, Height = 0.2, Color = "#00FF00" },
                new ZoomEvent { Start = S(1.2), Duration = S(0.7), Scale = 2, EaseSeconds = 0.1 }] };
            var first = p.Events.OfType<MarkerEvent>().First().Start; // cut after the live marker, which must survive
            p = Timeline.RemoveRange(p, first + S(0.5), first + S(1.5));
            p = p with { Export = p.Export with { Quality = ExportQuality.High } };
            await store.SaveAsync(p);
            var before = await HashAsync(media);

            // Steps 14-15: reopen, export, and look at the result.
            var reopened = (await store.LoadAsync(p.Id))!;
            Check(reopened.Events.SequenceEqual(p.Events) && reopened.Clips.SequenceEqual(p.Clips), "the saved project reopens with every edit");
            var mp4 = Path.Combine(folder, "export.mp4");
            await Exporter.ExportAsync(reopened, media, null, mp4);
            var info = await FFmpeg.ProbeAsync(mp4);
            Check(Math.Abs((info.Duration - Timeline.OutputDuration(p)).TotalSeconds) < 0.1 && info.Width == p.Width, $"MP4 is {info.Duration.TotalSeconds:0.00} s long after the cut (expected {Timeline.OutputDuration(p).TotalSeconds:0.00} s)");
            Check((info.Audio.Count == 1) == (p.AudioTracks.Count > 0), "MP4 has the mixed sound");
            var text = await FFmpeg.DescribeAsync("-i", mp4);
            Check(text.Contains("Second; step = #2") && text.Contains("Open the settings"), "MP4 has the chapters");
            async Task<SKColor> Pixel(double t, double x, double y)
            {
                var raw = (await Frames.GrabAsync(mp4, S(t), p.Width, p.Height, info.Duration))!;
                var i = ((int)(y * (p.Height - 1)) * p.Width + (int)(x * (p.Width - 1))) * 4;
                return new SKColor(raw[i + 2], raw[i + 1], raw[i]);
            }
            static bool Red(SKColor c) => c.Red > 200 && c.Green < 70 && c.Blue < 70;
            static bool Green(SKColor c) => c.Green > 200 && c.Red < 70 && c.Blue < 70;
            Check(!Red(await Pixel(0.9, 0.25, 0.5)), "no red box just before it should appear");
            Check(Red(await Pixel(1.1, 0.25, 0.5)), "red box is there when it should be");
            Check(!Red(await Pixel(2.1, 0.25, 0.5)), "red box is gone afterwards");
            Check(Red(await Pixel(1.55, 0.0, 0.5)) && !Red(await Pixel(1.55, 0.25, 0.5)), "the zoom enlarges the picture and the box together");
            Check(Green(await Pixel(0, 0.1, 0.1)) && Green(await Pixel(0.95, 0.1, 0.1)) && !Green(await Pixel(1.05, 0.1, 0.1)), "the privacy mask covers exactly its time range");

            foreach (var (format, name) in new[] { (ExportFormat.WebM, "export.webm"), (ExportFormat.Gif, "export.gif") })
            {
                await Exporter.ExportAsync(p with { Export = new() { Format = format, Height = 360 } }, media, null, Path.Combine(folder, name));
                Check((await FFmpeg.ProbeAsync(Path.Combine(folder, name))).Height == 360, $"{format} export works");
            }
            using (var cancel = new CancellationTokenSource(300))
            {
                var partial = Path.Combine(folder, "cancelled.mp4");
                try { await Exporter.ExportAsync(p, media, null, partial, null, cancel.Token); } catch (OperationCanceledException) { }
                Check(!File.Exists(partial) && Directory.GetFiles(folder, ".cancelled*").Length == 0, "a cancelled export leaves nothing behind");
            }
            Check(await GuideWriter.WriteAsync(p, media, null, Path.Combine(folder, "guide")) == 2, "the step-by-step guide is written");
            Check(await HashAsync(media) == before, "the original recording was not changed");
            Check(await HardwareEncoder.FindAsync() is var hw, $"GPU encoder: {hw?.Name ?? "none here, using software"}");

            var package = Path.Combine(folder, "test.showflow");
            await store.ExportPackageAsync(p, package);
            var other = new LocalProjectStore(Path.Combine(folder, "other"));
            var copy = await other.ImportPackageAsync(package);
            Check(copy.Events.SequenceEqual(p.Events) && File.Exists(other.MediaPath(copy)), "a .showflow file opens on another computer");
        }
        catch (Exception e) { Say("FAIL  " + e); failures++; }
        Say(failures == 0 ? "ALL CHECKS PASSED" : $"{failures} CHECKS FAILED");
        await File.WriteAllTextAsync(Path.Combine(folder, "self-test.log"), log.ToString());
        return failures == 0 ? 0 : 1;
    }

    /// <summary>"Showflow --self-test-speech FOLDER SPEECH.wav": downloads the smallest model and transcribes Kennedy's "ask not" sentence.</summary>
    /// <summary>
    /// The AI helper against a real Ollama: a made-up walkthrough transcript goes in, and a usable title, summary
    /// and chapters must come out.
    /// </summary>
    public static async Task<int> RunAssistantAsync(string folder, string server, string model)
    {
        Directory.CreateDirectory(folder);
        var log = new StringWriter(); var failures = 0;
        void Say(string s) { Console.WriteLine(s); log.WriteLine(s); }
        void Check(bool ok, string what) { Say($"{(ok ? "PASS" : "FAIL")}  {what}"); if (!ok) failures++; }
        try
        {
            string[] said =
            [
                "Hi, in this video I'll show you how to create a deal in Zoho CRM.", "First, open Zoho CRM and sign in.", "At the top, click the Deals tab.",
                "This is the list of all your deals.", "To make a new one, click the Create Deal button on the right.", "Type the deal name, for example Northside Dental renewal.",
                "Pick the account it belongs to.", "Then fill in the amount, five thousand dollars.", "Set the closing date to the end of the month.",
                "Choose the stage, I'll pick Qualification.", "Now click Save.", "The deal opens and you can see all its details.",
                "To move it along, drag it to the next stage on the board.", "You can also add a note here so your team knows what happened.", "That's it, you've created your first deal.",
            ];
            var p = new RecordingProject { Title = "Untitled recording", Client = "Northside Dental", Duration = TimeSpan.FromSeconds(said.Length * 8), Width = 1280, Height = 720,
                Events = said.Select((t, i) => (EditorEvent)new CaptionEvent { Start = TimeSpan.FromSeconds(i * 8), Duration = TimeSpan.FromSeconds(7), Text = t }).ToList() };
            var ollama = new Ollama(server);
            var models = await ollama.ModelsAsync();
            Check(models.Contains(model), $"the server lists {model} ({string.Join(", ", models)})");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var s = await ollama.SuggestAsync(model, p, new Request());
            Say($"      answered in {clock.Elapsed.TotalSeconds:0.0} s");
            Say($"      title: {s.Title}"); Say($"      summary: {s.Summary}");
            foreach (var c in s.Chapters) Say($"      {TimeText.Format(c.Start)} {c.Title} — {c.Steps}");
            Check(s.Title is { Length: > 3 }, "it writes a title");
            Check(s.Summary is { Length: > 20 }, "it writes a summary");
            Check(s.Chapters.Count >= 2 && s.Chapters[0].Start == TimeSpan.Zero, "it writes chapters, starting at the beginning");
            var q = Assistant.Apply(p, s);
            Check(q.Events.Count(e => e is MarkerEvent { Suggested: true }) == s.Chapters.Count && q.Events.OfType<CaptionEvent>().Count() == said.Length, "the chapters become markers and the transcript is untouched");
        }
        catch (Exception e) { Say("FAIL  " + e); failures++; }
        Say(failures == 0 ? "ALL CHECKS PASSED" : $"{failures} CHECKS FAILED");
        await File.WriteAllTextAsync(Path.Combine(folder, "self-test.log"), log.ToString());
        return failures == 0 ? 0 : 1;
    }

    /// <summary>Downloads the text models and finds an email in a short video, inside the packaged app.</summary>
    public static async Task<int> RunTextAsync(string folder)
    {
        Directory.CreateDirectory(folder);
        var log = new StringWriter(); var failures = 0;
        void Say(string s) { Console.WriteLine(s); log.WriteLine(s); }
        void Check(bool ok, string what) { Say($"{(ok ? "PASS" : "FAIL")}  {what}"); if (!ok) failures++; }
        try
        {
            await TextFinder.DownloadAsync();
            Check(TextFinder.IsReady, $"the text models download and are verified ({TextFinder.Megabytes} MB)");
            var still = Path.Combine(folder, "still.png");
            using (var bitmap = new SKBitmap(new SKImageInfo(1280, 720, SKColorType.Bgra8888, SKAlphaType.Opaque)))
            {
                using (var c = new SKCanvas(bitmap))
                using (var paint = new SKPaint { Color = new SKColor(30, 30, 30), TextSize = 26, IsAntialias = true, Typeface = SKTypeface.FromFamilyName("Arial") ?? SKTypeface.Default })
                { c.Clear(new SKColor(245, 245, 245)); c.DrawText("Account owner: mike.smith@example.org", 300, 400, paint); c.DrawText("Phone: 613-555-0142", 300, 500, paint); }
                await using var f = File.Create(still); bitmap.Encode(f, SKEncodedImageFormat.Png, 100);
            }
            var video = Path.Combine(folder, "text.mp4");
            await FFmpeg.RunAsync(["-y", "-loop", "1", "-i", still, "-t", "4", "-r", "30", "-pix_fmt", "yuv420p", "-c:v", "libx264", video]);
            using (var reader = new ScreenTextReader())
            using (var picture = SKBitmap.Decode(still).Copy(SKColorType.Bgra8888))
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var lines = reader.Read(picture);
                Say($"      read {lines.Count} lines in {clock.ElapsedMilliseconds} ms: {string.Join(" | ", lines.Select(l => l.Text))}");
                Check(lines.Any(l => l.Text.Contains("mike.smith@example.org")), "it reads text on screen");
            }
            var p = new RecordingProject { Width = 1280, Height = 720, Duration = TimeSpan.FromSeconds(4) };
            var finds = await PrivateText.ScanAsync(video, p);
            Say($"      found: {string.Join(", ", finds.Select(x => $"{x.Kind} {x.Start.TotalSeconds:0.0}–{x.End.TotalSeconds:0.0} s"))}");
            Check(finds.Count(x => x.Kind == "Email address") == 1 && finds.Count(x => x.Kind == "Phone number") == 1, "it finds the email and the phone number once each");
            Check(finds.All(x => x.Start == TimeSpan.Zero && x.End == p.Duration), "they stay covered the whole time they show");
        }
        catch (Exception e) { Say("FAIL  " + e); failures++; }
        Say(failures == 0 ? "ALL CHECKS PASSED" : $"{failures} CHECKS FAILED");
        await File.WriteAllTextAsync(Path.Combine(folder, "self-test.log"), log.ToString());
        return failures == 0 ? 0 : 1;
    }

    public static async Task<int> RunSpeechAsync(string folder, string speech)
    {
        Directory.CreateDirectory(folder);
        var log = new StringWriter(); var failures = 0;
        void Say(string s) { Console.WriteLine(s); log.WriteLine(s); }
        void Check(bool ok, string what) { Say($"{(ok ? "PASS" : "FAIL")}  {what}"); if (!ok) failures++; }
        try
        {
            var video = Path.Combine(folder, "speech.mkv");
            await FFmpeg.RunAsync(["-y", "-f", "lavfi", "-i", "color=c=blue:s=640x360:r=30", "-i", speech, "-shortest", "-c:v", "libx264", "-c:a", "pcm_s16le", video]);
            var model = Transcriber.Models[0];
            await Transcriber.DownloadAsync(model);
            Check(model.IsHere, "the speech model downloads and is verified");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var captions = await Transcriber.TranscribeAsync(video, 0, model, "en", new WordList("fellow americans = Fellow Citizens\ncountry = COUNTRY"));
            Say($"      {captions.Count} captions in {clock.Elapsed.TotalSeconds:0.0} s");
            foreach (var c in captions) Say($"      {c.Start.TotalSeconds:0.00}-{c.End.TotalSeconds:0.00} {c.Text}");
            var p = await Recorder.DescribeRecordingAsync(new RecordingProject { Title = "Speech" }, video);
            p = p with { Events = [.. captions, new MarkerEvent { Start = TimeSpan.Zero, Label = "Opening" }] };
            var said = Captions.Said(p, TimeSpan.Zero, p.Duration).ToLowerInvariant();
            Check(said.Contains("ask not") && said.Contains("your country can do for you"), "the words are right");
            Check(captions.Any(c => c.Text.Contains("Fellow Citizens")) && captions.Any(c => c.Text.Contains("COUNTRY")), "the word list corrects the text");
            Check(captions[0].Start.TotalSeconds < 1.5 && captions[^1].End.TotalSeconds is > 9 and < 11.5, "the times span the speech");
            var last = captions[^1];
            var cut = Timeline.RemoveRange(p, last.Start, last.End);
            Check(!Captions.ToSrt(cut).Contains(last.Text) && Timeline.OutputDuration(cut) < p.Duration, "a sentence can be cut by its text");
            var mp4 = Path.Combine(folder, "captions.mp4");
            await Exporter.ExportAsync(p with { BurnCaptions = true, Export = new() { SubtitleFile = true } }, video, null, mp4);
            Check(File.ReadAllText(Path.ChangeExtension(mp4, ".srt")).Contains(" --> "), "a subtitle file is written next to the video");
            var frame = (await Frames.GrabAsync(mp4, captions[0].Start + captions[0].Duration / 2, 640, 360, p.Duration))!;
            var white = 0; for (var i = 640 * 300 * 4; i < frame.Length; i += 4) if (frame[i] > 200 && frame[i + 1] > 200 && frame[i + 2] > 200) white++;
            Check(white > 100, "captions are drawn into the picture");
            await GuideWriter.WriteAsync(p, video, null, Path.Combine(folder, "guide"));
            Check(File.ReadAllText(Path.Combine(folder, "guide", "guide.md")).Contains("country", StringComparison.OrdinalIgnoreCase), "the guide uses what was said");
        }
        catch (Exception e) { Say("FAIL  " + e); failures++; }
        Say(failures == 0 ? "ALL CHECKS PASSED" : $"{failures} CHECKS FAILED");
        await File.WriteAllTextAsync(Path.Combine(folder, "self-test.log"), log.ToString());
        return failures == 0 ? 0 : 1;
    }

    private static async Task<string> HashAsync(string f)
    {
        await using var s = File.OpenRead(f);
        return Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(s));
    }
}
