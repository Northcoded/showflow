using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading.Channels;
using Showflow.Core;
using SkiaSharp;
using static Showflow.Media.FFmpeg;

namespace Showflow.Media;

public static class Exporter
{
    /// <summary>HD players assume BT.709 colour; converting and labelling it keeps reds red everywhere.</summary>
    internal const string ToYuv = "scale=out_color_matrix=bt709:out_range=tv";
    internal static readonly string[] ColorTags = ["-color_primaries", "bt709", "-color_trc", "bt709", "-colorspace", "bt709", "-color_range", "tv"];

    private sealed record Section(Clip Clip, int Frames);

    /// <summary>
    /// Renders the finished video. The recording is only ever read. If the graphics card's encoder fails partway (a
    /// driver can pass the quick test and still give up), it's done again on the processor.
    /// </summary>
    public static async Task ExportAsync(RecordingProject p, string source, IReadOnlyList<CursorSample>? cursor, string destination,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        Interlocked.Increment(ref _active);
        try { await ExportWithFallbackAsync(p, source, cursor, destination, progress, ct); }
        finally { Interlocked.Decrement(ref _active); }
    }

    private static int _active;
    /// <summary>Whether an export is running (an update waits for it before restarting).</summary>
    public static bool Busy => Volatile.Read(ref _active) > 0;

    private static async Task ExportWithFallbackAsync(RecordingProject p, string source, IReadOnlyList<CursorSample>? cursor, string destination,
        IProgress<double>? progress, CancellationToken ct)
    {
        var gpu = p.Export.HardwareEncoding && p.Export.Format == ExportFormat.Mp4 && await HardwareEncoder.FindAsync(ct) is not null;
        try { await ExportOnceAsync(p, source, cursor, destination, progress, ct); }
        catch (MediaException) when (gpu && !ct.IsCancellationRequested)
        {
            HardwareEncoder.Failed();
            await ExportOnceAsync(p with { Export = p.Export with { HardwareEncoding = false } }, source, cursor, destination, progress, ct);
        }
    }

    private static async Task ExportOnceAsync(RecordingProject p, string source, IReadOnlyList<CursorSample>? cursor, string destination,
        IProgress<double>? progress, CancellationToken ct)
    {
        if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase))
            throw new MediaException("Choose a different file: exporting here would replace the original recording.");
        if (p.Width < 2 || p.Height < 2) throw new MediaException("This recording has no video.");
        var s = p.Export;
        var fps = s.Format == ExportFormat.Gif ? Math.Min(12, p.FrameRate) : Math.Min(60, p.FrameRate);
        var height = s.Height > 0 ? s.Height : s.Format == ExportFormat.Gif ? Math.Min(720, p.Height) : p.Height;
        // A tall or square video keeps the chosen height for its long side's partner: 9:16 at 1080 is 608 × 1080.
        var (width, outHeight) = Framing.Size(p, height);
        height = outHeight;

        // Whole frames per clip, so that picture and sound stay together however many cuts there are.
        var sections = Timeline.Kept(p).Select(c => new Section(c, (int)Math.Round(c.OutputLength.TotalSeconds * fps))).Where(x => x.Frames > 0).ToList();
        var total = sections.Sum(x => x.Frames);
        if (total == 0) throw new MediaException("There is nothing left to export.");

        var work = Directory.CreateTempSubdirectory("showflow-export-");
        var part = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(destination))!, "." + Path.GetFileName(destination) + "." + Guid.NewGuid().ToString("N")[..8] + ".part");
        try
        {
            var args = await EncoderArguments(p, source, sections, width, height, fps, work.FullName, part, ct);
            using var encoder = Start(["-loglevel", "error", "-y", .. args], input: true);
            await using var kill = ct.Register(() => Kill(encoder));
            var errors = encoder.StandardError.ReadToEndAsync(CancellationToken.None);
            try { await RenderAsync(p, source, cursor, sections, width, height, fps, encoder.StandardInput.BaseStream, n => progress?.Report(0.98 * n / total), ct); }
            catch (IOException) when (!ct.IsCancellationRequested) { } // the encoder gave up; its own message below says why
            catch
            {
                Kill(encoder); // and wait, because Windows cannot delete the unfinished file while it is open
                await encoder.WaitForExitAsync(CancellationToken.None);
                throw;
            }
            finally { try { encoder.StandardInput.Close(); } catch (IOException) { } }
            await encoder.WaitForExitAsync(CancellationToken.None);
            ct.ThrowIfCancellationRequested();
            if (encoder.ExitCode != 0) throw new MediaException("Export failed: " + Summary(await errors));
            File.Move(part, destination, overwrite: true);
            if (s.SubtitleFile && Captions.Of(p).Any()) await File.WriteAllTextAsync(Path.ChangeExtension(destination, ".srt"), Captions.ToSrt(p), CancellationToken.None);
            progress?.Report(1);
        }
        finally
        {
            for (var attempt = 0; attempt < 10; attempt++)
                try { File.Delete(part); break; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { await Task.Delay(100, CancellationToken.None); } // a virus scanner may still be looking at it
            try { work.Delete(true); } catch (IOException) { }
        }
    }

    private static async Task<List<string>> EncoderArguments(RecordingProject p, string source, List<Section> sections, int width, int height, double fps,
        string work, string output, CancellationToken ct)
    {
        var s = p.Export;
        var codec = s.Format == ExportFormat.Mp4 && s.HardwareEncoding ? await HardwareEncoder.FindAsync(ct) : null;
        var args = new List<string>();
        if (codec is not null) args.AddRange(codec.Global);
        args.AddRange(["-f", "rawvideo", "-pixel_format", "bgra", "-video_size", $"{width}x{height}", "-framerate", N(fps), "-i", "pipe:0"]);
        if (s.Format == ExportFormat.Gif)
        {
            args.AddRange(["-filter_complex", "[0:v]split[a][b];[a]palettegen=stats_mode=diff[c];[b][c]paletteuse=dither=bayer:bayer_scale=4:diff_mode=rectangle", "-loop", "0", "-f", "gif", output]);
            return args;
        }
        var metadata = Path.Combine(work, "chapters.txt");
        await File.WriteAllTextAsync(metadata, ChapterMetadata(p, TimeSpan.FromSeconds(sections.Sum(x => x.Frames) / fps)), new UTF8Encoding(false), ct);
        args.AddRange(["-i", source, "-f", "ffmetadata", "-i", metadata]);
        var takes = AudioFilters.Takes(p, source);
        foreach (var t in takes) args.AddRange(["-i", AudioFilters.TakePath(source, t.Take)]);
        args.AddRange(["-map", "0:v:0", "-map_metadata", "2", "-map_chapters", "2"]);

        var mix = AudioFilters.Mix(p, 1, "mix");
        if (mix is not null || takes.Count > 0)
        {
            var graph = new StringBuilder(mix ?? $"anullsrc=r=48000:cl=stereo,atrim=0:{N(p.Duration)}[mix]");
            graph.Append(";[mix]asplit=").Append(sections.Count).Append(string.Concat(sections.Select((_, i) => $"[s{i}]")));
            for (var i = 0; i < sections.Count; i++)
            {
                var c = sections[i].Clip;
                var length = N(sections[i].Frames / fps);
                graph.Append($";[s{i}]atrim={N(c.Start)}:{N(c.End)},asetpts=PTS-STARTPTS,{AudioFilters.Tempo(c.Speed)},apad=whole_dur={length},atrim=0:{length},asetpts=PTS-STARTPTS[c{i}]");
            }
            graph.Append(';').Append(string.Concat(sections.Select((_, i) => $"[c{i}]"))).Append($"concat=n={sections.Count}:v=0:a=1[{(takes.Count > 0 ? "cut" : "out")}]");
            if (takes.Count > 0) graph.Append(';').Append(AudioFilters.Overlay(takes, "cut", 3, TimeSpan.Zero, "out"));
            if (graph.Length < 16000) args.AddRange(["-filter_complex", graph.ToString()]);
            else // too long for a Windows command line
            {
                var file = Path.Combine(work, "audio.txt");
                await File.WriteAllTextAsync(file, graph.ToString(), ct);
                args.AddRange(["-/filter_complex", file]);
            }
            args.AddRange(["-map", "[out]"]);
            args.AddRange(s.Format == ExportFormat.WebM ? ["-c:a", "libopus", "-b:a", "128k"] : ["-c:a", "aac", "-b:a", "192k"]);
        }
        var q = s.Quality;
        if (s.Format == ExportFormat.WebM)
            args.AddRange(["-vf", ToYuv + ",format=yuv420p", .. ColorTags, "-c:v", "libvpx-vp9", "-b:v", "0", "-crf", q switch { ExportQuality.Small => "40", ExportQuality.High => "24", _ => "32" }, "-row-mt", "1", "-deadline", "good", "-cpu-used", "5", "-f", "webm"]);
        else
        {
            if (codec is not null) args.AddRange(codec.Output(q));
            else args.AddRange(["-vf", ToYuv + ",format=yuv420p", "-c:v", "libx264", "-preset", "veryfast", "-crf", q switch { ExportQuality.Small => "28", ExportQuality.High => "16", _ => "21" }]);
            args.AddRange([.. ColorTags, "-movflags", "+faststart", "-f", "mp4"]);
        }
        args.Add(output);
        return args;
    }

    private static string Escape(string s)
    {
        var b = new StringBuilder();
        foreach (var c in s.ReplaceLineEndings(" ")) { if (c is '=' or ';' or '#' or '\\') b.Append('\\'); b.Append(c); }
        return b.ToString();
    }

    public static string ChapterMetadata(RecordingProject p, TimeSpan length)
    {
        var text = new StringBuilder(";FFMETADATA1\n").Append("title=").Append(Escape(p.Title)).Append('\n');
        var chapters = p.Events.OfType<MarkerEvent>().Where(m => m.Kind == MarkerKind.Chapter && !Timeline.IsRemoved(p, m.Start))
            .Select(m => (At: Timeline.ToOutput(p, m.Start), m.Label)).OrderBy(m => m.At).DistinctBy(m => (long)m.At.TotalMilliseconds).ToList();
        if (chapters.Count == 0) return text.ToString();
        if (chapters[0].At > TimeSpan.Zero) chapters.Insert(0, (TimeSpan.Zero, "Start")); // players expect the first chapter at zero
        for (var i = 0; i < chapters.Count; i++)
        {
            var end = i + 1 < chapters.Count ? chapters[i + 1].At : length;
            if (end <= chapters[i].At) continue;
            text.Append(CultureInfo.InvariantCulture, $"[CHAPTER]\nTIMEBASE=1/1000\nSTART={(long)chapters[i].At.TotalMilliseconds}\nEND={(long)end.TotalMilliseconds}\ntitle={Escape(chapters[i].Label)}\n");
        }
        return text.ToString();
    }

    private static async Task RenderAsync(RecordingProject p, string source, IReadOnlyList<CursorSample>? cursor, List<Section> sections,
        int width, int height, double fps, Stream output, Action<int> report, CancellationToken outer)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(outer);
        var ct = stop.Token;
        var compositor = new Compositor(p, cursor, PointerArt.Load(Path.GetDirectoryName(Path.GetFullPath(source))!));
        // Frames are composited on several cores but written in order; the channel bound also bounds memory.
        var queue = Channel.CreateBounded<Task<byte[]>>(Math.Clamp(Environment.ProcessorCount, 2, 8));
        // Frame buffers are reused: a fresh 8 MB array for every frame, twice, kept the garbage collector busy.
        var bytes = CameraFeed.FrameBytes(p, p.Width, p.Height);
        var pool = System.Buffers.ArrayPool<byte>.Create(Math.Max(bytes, width * height * 4) + 1, 32);
        var reader = Task.Run(async () =>
        {
            try
            {
                foreach (var (clip, frames) in sections)
                {
                    using var decoder = Decode(p, source, clip, frames, p.Width, p.Height, fps);
                    await using var kill = ct.Register(() => Kill(decoder));
                    var errors = decoder.StandardError.ReadToEndAsync(CancellationToken.None);
                    var ended = false; var kept = false;
                    var last = new byte[bytes];
                    for (var i = 0; i < frames; i++)
                    {
                        var raw = pool.Rent(bytes);
                        if (ended || !await ReadFrameAsync(decoder.StandardOutput.BaseStream, raw.AsMemory(0, bytes), ct))
                        {
                            // Past the end of the recording: the last frame again.
                            // The decoder pads to the end itself (tpad), so this is rare: near the end, repeat the last frame.
                            if (!kept) throw new MediaException("The recording could not be read: " + Summary(await errors));
                            ended = true;
                            Buffer.BlockCopy(last, 0, raw, 0, bytes);
                        }
                        else if (frames - i <= 4) { Buffer.BlockCopy(raw, 0, last, 0, bytes); kept = true; } // only near the end can one be needed again
                        var t = clip.Start + TimeSpan.FromSeconds(i * clip.Speed / fps);
                        await queue.Writer.WriteAsync(Task.Run(() => Compose(compositor, p, raw, p.Width, p.Height, width, height, t, pool), ct), ct);
                    }
                    Kill(decoder);
                }
                queue.Writer.Complete();
            }
            catch (Exception e) { queue.Writer.TryComplete(e); }
        }, CancellationToken.None);
        try
        {
            var done = 0;
            var size = width * height * 4;
            await foreach (var frame in queue.Reader.ReadAllAsync(outer))
            {
                var done1 = await frame;
                await output.WriteAsync(done1.AsMemory(0, size), outer);
                pool.Return(done1);
                if (++done % 10 == 0) report(done);
            }
            await output.FlushAsync(outer);
        }
        finally { stop.Cancel(); await reader; }
    }

    private static Process Decode(RecordingProject p, string source, Clip clip, int frames, int width, int height, double fps) => Start([
        "-loglevel", "error", "-ss", N(clip.Start), "-i", source, "-an",
        .. CameraFeed.PictureArgs(p, $"setpts=PTS/{N(clip.Speed)},fps={N(fps)}:start_time=0,tpad=stop=-1:stop_mode=clone", width, height),
        "-frames:v", frames.ToString(), "-f", "rawvideo", "-pix_fmt", "bgra", "pipe:1"], output: true);

    /// <summary>The finished frame: <paramref name="raw"/> itself when nothing is drawn on it, else a new buffer from <paramref name="pool"/> (and raw goes back).</summary>
    private static unsafe byte[] Compose(Compositor c, RecordingProject p, byte[] raw, int sw, int sh, int width, int height, TimeSpan t, System.Buffers.ArrayPool<byte> pool)
    {
        if (sw == width && sh == height && c.IsUntouched(t)) return raw;
        using var camera = CameraFeed.Picture(p, raw, sw, sh);
        var result = pool.Rent(width * height * 4);
        fixed (byte* from = raw) fixed (byte* to = result)
        {
            using var bitmap = new SKBitmap();
            bitmap.InstallPixels(new SKImageInfo(sw, sh, SKColorType.Bgra8888, SKAlphaType.Opaque), (nint)from);
            using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque), (nint)to, width * 4);
            c.Draw(surface.Canvas, bitmap, width, height, t, camera: camera);
            surface.Canvas.Flush();
        }
        pool.Return(raw);
        return result;
    }

    /// <summary>
    /// One finished frame as a PNG, at the recording's full size. <paramref name="plain"/> leaves out the
    /// background and frame, as the step-by-step guide wants.
    /// </summary>
    public static async Task<byte[]> ScreenshotAsync(RecordingProject p, string source, IReadOnlyList<CursorSample>? cursor, TimeSpan t, bool ignoreZoom = false, CancellationToken ct = default, bool plain = false)
    {
        var raw = await (plain ? Frames.GrabAsync(source, t, p.Width, p.Height, p.Duration, ct) : Frames.GrabAsync(p, source, t, p.Width, p.Height, ct))
            ?? throw new MediaException("There is no picture at that time.");
        using var bitmap = new SKBitmap(new SKImageInfo(p.Width, p.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        System.Runtime.InteropServices.Marshal.Copy(raw, 0, bitmap.GetPixels(), Math.Min(raw.Length, bitmap.ByteCount));
        using var camera = plain ? null : CameraFeed.Picture(p, raw, p.Width, p.Height);
        var (w, h) = plain ? (p.Width, p.Height) : Framing.Size(p, p.Height);
        using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque));
        new Compositor(p, cursor, PointerArt.Load(Path.GetDirectoryName(Path.GetFullPath(source))!)).Draw(surface.Canvas, bitmap, w, h, t, ignoreZoom, plain: plain, camera: camera);
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}

public static class Frames
{
    /// <summary>Exactly one decoded frame (BGRA). Near the very end it steps back to the last frame there is.</summary>
    /// <summary>One frame with the camera picture under it, when the recording has one (see <see cref="CameraFeed"/>).</summary>
    public static async Task<byte[]?> GrabAsync(RecordingProject p, string source, TimeSpan t, int width, int height, CancellationToken ct = default)
    {
        if (!CameraFeed.Has(p)) return await GrabAsync(source, t, width, height, p.Duration, ct);
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        foreach (var back in new[] { 0, 0.1, 0.5, 2 })
        {
            var at = t - TimeSpan.FromSeconds(back);
            if (at < TimeSpan.Zero) at = TimeSpan.Zero;
            var raw = await RunAsync(["-ss", N(at), "-i", source, .. CameraFeed.PictureArgs(p, "tpad=stop=-1:stop_mode=clone", width, height), "-frames:v", "1", "-f", "rawvideo", "-pix_fmt", "bgra", "pipe:1"], ct);
            if (raw.Length >= CameraFeed.FrameBytes(p, width, height)) return raw;
            if (raw.Length >= width * height * 4) return raw; // the camera had nothing yet: the screen alone
            if (at == TimeSpan.Zero) break;
        }
        return null;
    }

    public static async Task<byte[]?> GrabAsync(string source, TimeSpan t, int width, int height, TimeSpan duration, CancellationToken ct = default)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        foreach (var back in new[] { 0, 0.1, 0.5, 2 })
        {
            var at = t - TimeSpan.FromSeconds(back);
            if (at < TimeSpan.Zero) at = TimeSpan.Zero;
            var raw = await RunAsync(["-ss", N(at), "-i", source, "-map", "0:v:0", "-frames:v", "1", "-vf", $"scale={width}:{height}:flags=bicubic", "-f", "rawvideo", "-pix_fmt", "bgra", "pipe:1"], ct);
            if (raw.Length >= width * height * 4) return raw;
            if (at == TimeSpan.Zero) break;
        }
        return null;
    }
}

/// <summary>Finds a GPU encoder by actually trying it, because being listed does not mean it works.</summary>
public sealed record HardwareEncoder(string Name, string[] Global, Func<ExportQuality, string[]> Output)
{
    private static Task<HardwareEncoder?>? _found;
    public static Task<HardwareEncoder?> FindAsync(CancellationToken ct = default) => _found ??= SearchAsync();
    /// <summary>The encoder found gave up on a real export: don't use it again until Showflow restarts.</summary>
    public static void Failed() => _found = Task.FromResult<HardwareEncoder?>(null);

    private static int Q(ExportQuality q) => q switch { ExportQuality.Small => 30, ExportQuality.High => 18, _ => 24 };
    private static async Task<HardwareEncoder?> SearchAsync()
    {
        var all = new List<HardwareEncoder>
        {
            new("h264_nvenc", [], q => ["-vf", Exporter.ToYuv + ",format=yuv420p", "-c:v", "h264_nvenc", "-rc", "vbr", "-cq", $"{Q(q)}", "-b:v", "0"]),
            new("h264_qsv", [], q => ["-vf", Exporter.ToYuv + ",format=nv12", "-c:v", "h264_qsv", "-global_quality", $"{Q(q)}"]),
        };
        if (OperatingSystem.IsWindows())
            all.Add(new("h264_amf", [], q => ["-vf", Exporter.ToYuv + ",format=nv12", "-c:v", "h264_amf", "-rc", "cqp", "-qp_i", $"{Q(q)}", "-qp_p", $"{Q(q)}"]));
        else if (Directory.Exists("/dev/dri"))
            foreach (var node in Directory.GetFiles("/dev/dri", "renderD*").Order())
                all.Add(new("h264_vaapi", ["-vaapi_device", node], q => ["-vf", Exporter.ToYuv + ",format=nv12,hwupload", "-c:v", "h264_vaapi", "-qp", $"{Q(q)}"]));
        foreach (var e in all)
            try
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await RunAsync([.. e.Global, "-f", "lavfi", "-i", "color=s=640x360:r=30:d=0.3", .. e.Output(ExportQuality.Balanced), "-f", "null", "-"], limit.Token);
                return e;
            }
            catch (Exception x) when (x is MediaException or OperationCanceledException) { }
        return null;
    }
}
