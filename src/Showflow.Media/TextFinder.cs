using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Showflow.Core;
using SkiaSharp;

namespace Showflow.Media;

/// <summary>A line of text found in a picture, in that picture's pixels.</summary>
public sealed record FoundText(string Text, SKRectI Box, double Score);

/// <summary>Something private in a recording: what kind, where (0–1 of the picture) and when.</summary>
public sealed record PrivateFind(string Kind, double X, double Y, double Width, double Height, TimeSpan Start, TimeSpan End)
{
    /// <summary>Where it moved, for something that scrolled; null when it stayed put.</summary>
    public List<PathPoint>? Path { get; init; }
}

/// <summary>
/// Reads text in pictures, entirely on this computer: PaddleOCR's small detection and English recognition models
/// (Apache 2.0) through ONNX Runtime. The models are downloaded once from GitHub and checked against fixed hashes.
/// </summary>
public static class TextFinder
{
    public sealed record Model(string File, string Sha256, long Bytes)
    {
        public string Location => Path.Combine(Transcriber.ModelFolder, File);
        public bool IsHere => System.IO.File.Exists(Location) && new FileInfo(Location).Length == Bytes;
    }

    private const string Source = "https://github.com/GreatV/oar-ocr/releases/download/v0.3.0/";
    public static readonly Model Finder = new("pp-ocrv4_mobile_det.onnx", "ab2a50dcd2c340852f2d0fbfa547d5eec79a0d04a774eb0b622d96d0d9d2ceeb", 4826518);
    public static readonly Model Reader = new("en_pp-ocrv4_mobile_rec.onnx", "40c07c5e431a4c59d7b5a1fefdba2fddb962c939d626c4dbf1d32965ab533431", 7710963);
    public static long Megabytes => (Finder.Bytes + Reader.Bytes) >> 20;
    public static bool IsReady => Finder.IsHere && Reader.IsHere;

    private static readonly SemaphoreSlim Busy = new(1, 1);

    public static async Task DownloadAsync(IProgress<double>? progress = null, CancellationToken ct = default)
    {
        await Busy.WaitAsync(ct);
        try
        {
            long total = Finder.Bytes + Reader.Bytes, before = 0;
            foreach (var m in new[] { Finder, Reader })
            {
                var start = before;
                if (!m.IsHere) await FetchAsync(m, new Progress<long>(n => progress?.Report((start + n) / (double)total)), ct);
                before += m.Bytes;
            }
            progress?.Report(1);
        }
        finally { Busy.Release(); }
    }

    private static async Task FetchAsync(Model m, IProgress<long> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(Transcriber.ModelFolder);
        var part = m.Location + "." + Guid.NewGuid().ToString("N")[..8] + ".part";
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
        try
        {
            var url = new Uri(Source + m.File);
            HttpResponseMessage answer;
            for (var hop = 0; ; hop++)
            {
                answer = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
                if ((int)answer.StatusCode is < 300 or >= 400 || answer.Headers.Location is not { } next || hop > 5) break;
                answer.Dispose();
                url = new Uri(url, next);
                if (url.Scheme != "https") throw new MediaException("The text model download was redirected somewhere unsafe.");
            }
            using (answer)
            {
                if (!answer.IsSuccessStatusCode) throw new MediaException($"The text model could not be downloaded (error {(int)answer.StatusCode}). Try again later.");
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using (var from = await answer.Content.ReadAsStreamAsync(ct))
                await using (var to = File.Create(part))
                {
                    var buffer = new byte[1 << 17]; long done = 0;
                    while (await from.ReadAsync(buffer, ct) is > 0 and var n)
                    {
                        if ((done += n) > m.Bytes) throw new MediaException("The text model was not the expected file, so it was not kept.");
                        hash.AppendData(buffer, 0, n);
                        await to.WriteAsync(buffer.AsMemory(0, n), ct);
                        progress.Report(done);
                    }
                }
                if (!Convert.ToHexString(hash.GetHashAndReset()).Equals(m.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new MediaException("The text model was damaged on the way here. Please try again.");
            }
            File.Move(part, m.Location, overwrite: true);
        }
        catch (HttpRequestException e) { throw new MediaException("The text model could not be downloaded. Check the internet connection. " + e.Message); }
        finally { File.Delete(part); }
    }
}

/// <summary>Finds and reads lines of text. Not thread-safe; one per scan.</summary>
public sealed class ScreenTextReader : IDisposable
{
    // PaddleOCR's English characters, in the order the model was trained with. Its list ends with a space, and the
    // model adds one more space of its own: 95 + 1, after the "nothing here" class at 0.
    private static readonly string Characters = "0123456789:;<=>?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[\\]^_`abcdefghijklmnopqrstuvwxyz{|}~!\"#$%&'()*+,-./  ";
    private readonly InferenceSession _finder, _reader;

    public ScreenTextReader(string? finder = null, string? reader = null)
    {
        var options = new SessionOptions { IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount, 1, 8), GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
        _finder = new InferenceSession(finder ?? TextFinder.Finder.Location, options);
        _reader = new InferenceSession(reader ?? TextFinder.Reader.Location, options);
    }

    public void Dispose() { _finder.Dispose(); _reader.Dispose(); }
    /// <summary>How long finding the lines took in the last read, for tuning.</summary>
    public long FindMilliseconds { get; private set; }

    /// <summary>
    /// Every line of text in a BGRA picture, with its box in that picture's pixels. <paramref name="longOnly"/> skips
    /// boxes less than about three letters long, such as icons, which is much quicker when only long details matter.
    /// </summary>
    public List<FoundText> Read(SKBitmap picture, int longestSide = 1920, bool longOnly = false)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var boxes = Find(picture, longestSide).Where(b => !longOnly || b.Width >= b.Height * 2.5).ToList();
        FindMilliseconds = watch.ElapsedMilliseconds;
        // Lines of similar shape are read together; each batch is padded to its widest line.
        var found = new List<FoundText>();
        foreach (var batch in boxes.OrderBy(b => (double)b.Width / b.Height).Chunk(1))
            found.AddRange(ReadLines(picture, batch).OfType<FoundText>().Where(l => l.Text.Length > 0));
        return found;
    }

    private List<SKRectI> Find(SKBitmap picture, int longestSide)
    {
        int w = picture.Width, h = picture.Height;
        var scale = Math.Min(1.0, (double)longestSide / Math.Max(w, h));
        int sw = Math.Max(32, (int)Math.Round(w * scale / 32) * 32), sh = Math.Max(32, (int)Math.Round(h * scale / 32) * 32);
        using var small = picture.Resize(new SKImageInfo(sw, sh, SKColorType.Bgra8888, SKAlphaType.Opaque), SKFilterQuality.Medium);
        var plane = sw * sh;
        var data = new float[3 * plane];
        float[] mean = [0.485f, 0.456f, 0.406f], std = [0.229f, 0.224f, 0.225f];
        var px = small.GetPixelSpan();
        for (var k = 0; k < plane; k++)
            for (var c = 0; c < 3; c++) data[c * plane + k] = (px[k * 4 + c] / 255f - mean[c]) / std[c]; // blue, green, red: the order PaddleOCR reads in
        using var result = _finder.Run([NamedOnnxValue.CreateFromTensor(_finder.InputMetadata.Keys.First(), new DenseTensor<float>(data, [1, 3, sh, sw]))]);
        var map = result.First().AsTensor<float>().ToArray();

        // Areas of likely text, grouped into separate pieces, each widened a little as PaddleOCR does.
        var seen = new bool[sw * sh];
        var boxes = new List<SKRectI>();
        var stack = new Stack<int>();
        for (var start = 0; start < sw * sh; start++)
        {
            if (seen[start] || map[start] <= 0.3f) continue;
            int x0 = int.MaxValue, y0 = int.MaxValue, x1 = 0, y1 = 0, count = 0; double sum = 0;
            seen[start] = true; stack.Push(start);
            while (stack.Count > 0)
            {
                var k = stack.Pop(); int x = k % sw, y = k / sw;
                var v = map[k]; sum += v; count++;
                x0 = Math.Min(x0, x); y0 = Math.Min(y0, y); x1 = Math.Max(x1, x); y1 = Math.Max(y1, y);
                void Try(int nx, int ny) { if (nx >= 0 && ny >= 0 && nx < sw && ny < sh && !seen[ny * sw + nx] && map[ny * sw + nx] > 0.3f) { seen[ny * sw + nx] = true; stack.Push(ny * sw + nx); } }
                Try(x - 1, y); Try(x + 1, y); Try(x, y - 1); Try(x, y + 1);
            }
            int bw = x1 - x0 + 1, bh = y1 - y0 + 1;
            if (Math.Min(bw, bh) < 3 || sum / count < 0.6) continue;
            var grow = bw * bh * 1.5 / (2.0 * (bw + bh));
            double fx = (double)w / sw, fy = (double)h / sh;
            var r = new SKRectI((int)Math.Floor((x0 - grow) * fx), (int)Math.Floor((y0 - grow) * fy), (int)Math.Ceiling((x1 + 1 + grow) * fx), (int)Math.Ceiling((y1 + 1 + grow) * fy));
            r.Intersect(new SKRectI(0, 0, w, h));
            if (r.Width >= 4 && r.Height >= 4) boxes.Add(r);
        }
        return boxes;
    }

    private FoundText?[] ReadLines(SKBitmap picture, SKRectI[] boxes)
    {
        const int height = 48;
        var widths = boxes.Select(b => Math.Clamp((int)Math.Round((double)height * b.Width / b.Height), 16, 3200)).ToArray();
        int width = widths.Max(), plane = width * height;
        var data = new float[boxes.Length * 3 * plane]; // padding stays 0, as PaddleOCR pads
        using var paint = new SKPaint { FilterQuality = SKFilterQuality.High };
        for (var n = 0; n < boxes.Length; n++)
        {
            using var crop = new SKBitmap(new SKImageInfo(widths[n], height, SKColorType.Bgra8888, SKAlphaType.Opaque));
            using (var c = new SKCanvas(crop)) c.DrawBitmap(picture, boxes[n], new SKRect(0, 0, widths[n], height), paint);
            var px = crop.GetPixelSpan();
            var at = n * 3 * plane;
            for (var y = 0; y < height; y++)
                for (var x = 0; x < widths[n]; x++)
                {
                    var i = (y * widths[n] + x) * 4;
                    for (var ch = 0; ch < 3; ch++) data[at + ch * plane + y * width + x] = px[i + ch] / 127.5f - 1;
                }
        }
        using var result = _reader.Run([NamedOnnxValue.CreateFromTensor(_reader.InputMetadata.Keys.First(), new DenseTensor<float>(data, [boxes.Length, 3, height, width]))]);
        var tensor = result.First().AsTensor<float>();
        int steps = tensor.Dimensions[1], classes = tensor.Dimensions[2];
        var odds = tensor.ToArray();
        var lines = new FoundText?[boxes.Length];
        for (var n = 0; n < boxes.Length; n++)
        {
            var text = new System.Text.StringBuilder();
            double sure = 0; var kept = 0; var before = 0;
            var used = (int)Math.Ceiling(steps * (double)widths[n] / width); // the padding reads as nothing
            for (var s = 0; s < used; s++)
            {
                var row = (n * steps + s) * classes;
                var best = 0; var top = float.MinValue;
                for (var k = 0; k < classes; k++) if (odds[row + k] > top) { top = odds[row + k]; best = k; }
                if (best != 0 && best != before && best - 1 < Characters.Length) { text.Append(Characters[best - 1]); sure += top; kept++; }
                before = best;
            }
            lines[n] = kept == 0 ? null : new FoundText(text.ToString().Trim(), boxes[n], sure / kept);
        }
        return lines;
    }
}

/// <summary>Spots private details in text the reader found: emails, phone numbers and card numbers.</summary>
public static partial class PrivateText
{
    [GeneratedRegex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9\-]+(\.[A-Za-z0-9\-]+)*\.[A-Za-z]{2,}")] private static partial Regex Email();
    [GeneratedRegex(@"(?<![\d])(\+?1[\s.\-]?)?\(?\d{3}\)?[\s.\-]?\d{3}[\s.\-]\d{4}(?![\d])")] private static partial Regex Phone();
    [GeneratedRegex(@"(?<![\d])\d(?:[ \-]?\d){12,18}(?![\d])")] private static partial Regex LongNumber();

    /// <summary>The private parts of one line of text: what kind, and where along the line (0–1).</summary>
    public static IEnumerable<(string Kind, double From, double To)> In(string line)
    {
        if (line.Length == 0) yield break;
        double L = line.Length;
        foreach (Match m in Email().Matches(line)) yield return ("Email address", m.Index / L, (m.Index + m.Length) / L);
        foreach (Match m in LongNumber().Matches(line))
            if (Luhn(m.Value)) yield return ("Card number", m.Index / L, (m.Index + m.Length) / L);
        foreach (Match m in Phone().Matches(line)) yield return ("Phone number", m.Index / L, (m.Index + m.Length) / L);
    }

    /// <summary>Card numbers pass the Luhn check; most other long numbers don't.</summary>
    public static bool Luhn(string number)
    {
        var digits = number.Where(char.IsDigit).Select(c => c - '0').ToArray();
        if (digits.Length is < 13 or > 19) return false;
        var sum = 0;
        for (var i = 0; i < digits.Length; i++)
        {
            var d = digits[digits.Length - 1 - i];
            if (i % 2 == 1 && (d *= 2) > 9) d -= 9;
            sum += d;
        }
        return sum % 10 == 0;
    }

    /// <summary>
    /// Looks at the recording every <paramref name="every"/> and returns each private detail with where and when it showed.
    /// The same detail in about the same place on following looks counts as one.
    /// </summary>
    public static async Task<List<PrivateFind>> ScanAsync(string file, RecordingProject p, IProgress<double>? progress = null, CancellationToken ct = default, double every = 1.0)
    {
        if (!TextFinder.IsReady) throw new MediaException("The text model isn’t downloaded yet.");
        // 1. Every sighting of something private, at each look.
        var seen = new List<(TimeSpan T, string Kind, string Key, double X, double Y, double W, double H)>();
        var times = new List<TimeSpan>();
        for (var t = 0.0; t < p.Duration.TotalSeconds; t += every) times.Add(TimeSpan.FromSeconds(t));
        if (times.Count == 0) return [];
        using (var reader = new ScreenTextReader())
        {
            byte[]? lastLook = null; List<FoundText> lastLines = [];
            for (var n = 0; n < times.Count; n++)
            {
                ct.ThrowIfCancellationRequested();
                var t = times[n];
                var raw = await Frames.GrabAsync(file, t, p.Width, p.Height, p.Duration, ct);
                if (raw is not null)
                {
                    var look = Thumbnail(raw, p.Width, p.Height);
                    // A screen that hasn't changed since the last look has the same text: no need to read it again.
                    if (lastLook is null || Changed(look, lastLook))
                        lastLines = await Task.Run(() =>
                        {
                            using var bitmap = new SKBitmap(new SKImageInfo(p.Width, p.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
                            System.Runtime.InteropServices.Marshal.Copy(raw, 0, bitmap.GetPixels(), Math.Min(raw.Length, bitmap.ByteCount));
                            return reader.Read(bitmap, longOnly: true);
                        }, ct);
                    lastLook = look;
                    foreach (var line in lastLines)
                        foreach (var (kind, from, to) in In(line.Text))
                        {
                            var b = line.Box;
                            double x = (b.Left + b.Width * from) / p.Width, wd = b.Width * (to - from) / p.Width;
                            // A little extra round each find, since letters differ in width.
                            var spare = b.Height * 0.8 / p.Width;
                            var key = new string(line.Text.Substring((int)(from * line.Text.Length), Math.Max(1, (int)((to - from) * line.Text.Length))).Where(char.IsLetterOrDigit).ToArray());
                            seen.Add((t, kind, key, Math.Max(0, x - spare), (double)b.Top / p.Height, Math.Min(1, wd + 2 * spare), (double)b.Height / p.Height));
                        }
                }
                progress?.Report((n + 1) * 0.8 / times.Count);
            }
        }

        // 2. Sightings of the same thing at following looks make one track, even when it moved.
        var tracks = new List<List<(TimeSpan T, string Kind, string Key, double X, double Y, double W, double H)>>();
        foreach (var group in seen.GroupBy(x => x.T).OrderBy(g => g.Key))
        {
            var taken = new HashSet<int>();
            foreach (var x in group)
            {
                var best = -1; var bestDistance = double.MaxValue;
                for (var i = 0; i < tracks.Count; i++)
                {
                    var last = tracks[i][^1];
                    if (taken.Contains(i) || !SameText(last.Key, x.Key) || last.T < x.T - TimeSpan.FromSeconds(every * 5.5)) continue; // missed at a few looks (blur, a selection): still the same one
                    var d = Math.Abs(last.X - x.X) + Math.Abs(last.Y - x.Y);
                    if (d < bestDistance) { bestDistance = d; best = i; }
                }
                if (best >= 0) { tracks[best].Add(x); taken.Add(best); }
                else { tracks.Add([x]); taken.Add(tracks.Count - 1); }
            }
        }

        // 3. Each covers from the look before its first sighting to the look after its last: in between nobody checked.
        //    One that moved is followed frame by frame, so its cover moves with it.
        var finds = new List<PrivateFind>();
        for (var i = 0; i < tracks.Count; i++)
        {
            var track = tracks[i];
            var start = track[0].T - TimeSpan.FromSeconds(every); if (start < TimeSpan.Zero) start = TimeSpan.Zero;
            var end = track[^1].T + TimeSpan.FromSeconds(every); if (end > p.Duration) end = p.Duration;
            // The usual size, not the largest: one misreading that runs a word into the email shouldn't widen it everywhere.
            double w = Median(track.Select(x => x.W)), h = Median(track.Select(x => x.H));
            var moved = track.Any(x => Math.Abs(x.X - track[0].X) > 0.004 || Math.Abs(x.Y - track[0].Y) > 0.004);
            var find = new PrivateFind(track[0].Kind, track[0].X, track[0].Y, w, h, start, end);
            if (moved || await MovesAsync(file, p, start, end, ct))
            {
                var path = await MotionTracker.FollowAsync(file, p, start, end, w, h, track.Select(x => new MotionTracker.Anchor(x.T, x.X, x.Y)).ToList(), ct);
                if (path.Count > 1) find = find with { X = path[0].X, Y = path[0].Y, Path = path };
            }
            finds.Add(find);
            progress?.Report(0.8 + 0.2 * (i + 1) / tracks.Count);
        }
        return finds;
    }

    private static double Median(IEnumerable<double> v) { var s = v.OrderBy(x => x).ToList(); return s[s.Count / 2]; }

    /// <summary>
    /// Whether two readings are the same detail. The reader sometimes runs a word into it or misreads a letter, which
    /// mustn't split one email into two covers.
    /// </summary>
    public static bool SameText(string a, string b)
    {
        if (a == b) return true;
        // Numbers must match exactly: two phone numbers a digit apart are two different people.
        if (a.All(char.IsDigit) || b.All(char.IsDigit)) return false;
        if (Math.Min(a.Length, b.Length) >= 6 && (a.EndsWith(b, StringComparison.Ordinal) || b.EndsWith(a, StringComparison.Ordinal) || a.Contains(b, StringComparison.Ordinal) || b.Contains(a, StringComparison.Ordinal))) return true;
        if (Math.Abs(a.Length - b.Length) > 2 || a.Length < 8) return false;
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
            for (var j = 1; j <= b.Length; j++)
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
        return d[a.Length, b.Length] <= 2;
    }

    /// <summary>
    /// The lines in <paramref name="all"/> that are the same text as <paramref name="chosen"/> just before and after it:
    /// where it was before the page scrolled, and where it went. Each step takes the nearest sighting that starts within
    /// two seconds, so the same words elsewhere on screen don't join in.
    /// </summary>
    public static List<ScreenLine> Track(IReadOnlyList<ScreenLine> all, ScreenLine chosen)
    {
        var key = ScreenIndex.Key(chosen.Text);
        var same = all.Where(l => l != chosen && SameText(ScreenIndex.Key(l.Text), key)).ToList();
        var gap = TimeSpan.FromSeconds(2);
        static double Distance(ScreenLine a, ScreenLine b) => Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y);
        var track = new List<ScreenLine> { chosen };
        for (var at = chosen; ;)
        {
            var next = same.Where(l => l.Start > at.Start && l.Start <= at.End + gap && !track.Contains(l)).OrderBy(l => Distance(l, at)).FirstOrDefault();
            if (next is null) break;
            track.Add(next); at = next;
        }
        for (var at = chosen; ;)
        {
            var before = same.Where(l => l.Start < at.Start && l.End >= at.Start - gap && !track.Contains(l)).OrderBy(l => Distance(l, at)).FirstOrDefault();
            if (before is null) break;
            track.Insert(0, before); at = before;
        }
        return track;
    }

    /// <summary>
    /// A cover for a line found with Find, kept on it while the page scrolls: its sightings before and after are joined
    /// (<see cref="Track"/>) and, if anything moves, followed frame by frame like the private-details covers.
    /// </summary>
    public static async Task<AnnotationEvent> CoverLineAsync(string file, RecordingProject p, IReadOnlyList<ScreenLine> all, ScreenLine chosen, CancellationToken ct = default)
    {
        var track = Track(all, chosen);
        double w = Median(track.Select(l => l.Width)), h = Median(track.Select(l => l.Height));
        // A little spare all round, the same height-based amount across and down.
        var spareY = h * 0.3; var spareX = spareY * p.Height / Math.Max(1, p.Width);
        var start = track[0].Start - TimeSpan.FromSeconds(1); if (start < TimeSpan.Zero) start = TimeSpan.Zero;
        var end = track.Max(l => l.End); if (end > p.Duration) end = p.Duration;
        var cover = new AnnotationEvent
        {
            Shape = AnnotationShape.Mask, Color = "#1F2937", Animate = false, Text = "Text on screen",
            X = Math.Max(0, chosen.X - spareX), Y = Math.Max(0, chosen.Y - spareY), Width = Math.Min(1, w + 2 * spareX), Height = Math.Min(1, h + 2 * spareY),
            Start = start, Duration = end - start,
        };
        var moved = track.Any(l => Math.Abs(l.X - track[0].X) > 0.004 || Math.Abs(l.Y - track[0].Y) > 0.004);
        if (!moved && !await MovesAsync(file, p, start, end, ct))
            return cover with { X = Math.Max(0, track[0].X - spareX), Y = Math.Max(0, track[0].Y - spareY) };
        // A line runs from its first look to one look past its last, so it was last seen a look before its end.
        var every = all.Select(l => l.End - l.Start).Where(d => d > TimeSpan.Zero).DefaultIfEmpty(TimeSpan.FromSeconds(1)).Min();
        var anchors = track.SelectMany(l => l.End - every > l.Start
            ? new[] { new MotionTracker.Anchor(l.Start, l.X, l.Y), new MotionTracker.Anchor(l.End - every, l.X, l.Y) }
            : new[] { new MotionTracker.Anchor(l.Start, l.X, l.Y) }).ToList();
        var path = await MotionTracker.FollowAsync(file, p, start, end, w, h, anchors, ct);
        if (path.Count < 2) return cover;
        var padded = path.Select(q => q with { X = Math.Max(0, q.X - spareX), Y = Math.Max(0, q.Y - spareY), W = q.W > 0 ? q.W + 2 * spareX : 0, H = q.H > 0 ? q.H + 2 * spareY : 0 }).ToList();
        return cover with { X = padded[0].X, Y = padded[0].Y, Path = padded };
    }

    /// <summary>Whether anything on screen changes between two moments, checked at the start, middle and end.</summary>
    private static async Task<bool> MovesAsync(string file, RecordingProject p, TimeSpan from, TimeSpan to, CancellationToken ct)
    {
        byte[]? first = null;
        foreach (var t in new[] { from, from + (to - from) / 2, to - TimeSpan.FromSeconds(0.05) })
        {
            if (await Frames.GrabAsync(file, t < from ? from : t, p.Width, p.Height, p.Duration, ct) is not { } raw) continue;
            var look = Thumbnail(raw, p.Width, p.Height);
            if (first is null) first = look; else if (Changed(first, look)) return true;
        }
        return false;
    }

    /// <summary>Cover boxes for what the text finder spotted, leaving out anything already covered.</summary>
    public static List<AnnotationEvent> Covers(RecordingProject p, IEnumerable<PrivateFind> finds)
    {
        static bool Covers(AnnotationEvent a, PrivateFind f) =>
            a.IsRedaction && a.Start <= f.Start && a.End >= f.End &&
            a.X <= f.X + 0.002 && a.Y <= f.Y + 0.002 && a.X + a.Width >= f.X + f.Width - 0.002 && a.Y + a.Height >= f.Y + f.Height - 0.002;
        var existing = p.Events.OfType<AnnotationEvent>().ToList();
        return finds.Where(f => !existing.Any(a => Covers(a, f)))
            .Select(f => new AnnotationEvent { Shape = AnnotationShape.Mask, X = f.X, Y = f.Y, Width = f.Width, Height = f.Height, Start = f.Start, Duration = f.End - f.Start, Color = "#1F2937", Text = f.Kind, Animate = false, Path = f.Path })
            .ToList();
    }

    /// <summary>A 480-wide grey copy, enough to tell whether anything on screen changed, even one line of text.</summary>
    internal static byte[] Thumbnail(byte[] bgra, int w, int h)
    {
        int tw = Math.Min(480, w), th = Math.Max(1, h * tw / w);
        var t = new byte[tw * th];
        for (var y = 0; y < th; y++)
            for (var x = 0; x < tw; x++)
            {
                var i = ((y * h / th) * w + x * w / tw) * 4;
                t[y * tw + x] = (byte)((bgra[i] + bgra[i + 1] * 2 + bgra[i + 2]) / 4);
            }
        return t;
    }

    /// <summary>
    /// Whether the screen changed between two looks. Any few clearly changed spots count, not an average: a new line of
    /// text is a tiny part of the screen, and missing it could leave something private uncovered.
    /// </summary>
    internal static bool Changed(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return true;
        var changed = 0;
        for (var i = 0; i < a.Length; i++)
            if (Math.Abs(a[i] - b[i]) > 24 && ++changed >= 3) return true;
        return false;
    }

    private static double Overlap(PrivateFind a, PrivateFind b)
    {
        double w = Math.Min(a.X + a.Width, b.X + b.Width) - Math.Max(a.X, b.X), h = Math.Min(a.Y + a.Height, b.Y + b.Height) - Math.Max(a.Y, b.Y);
        if (w <= 0 || h <= 0) return 0;
        return w * h / Math.Min(a.Width * a.Height, b.Width * b.Height);
    }
}
