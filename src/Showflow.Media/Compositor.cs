using Showflow.Core;
using SkiaSharp;

namespace Showflow.Media;

/// <summary>
/// Draws one finished frame: the recording, the camera, and the markup. The preview and the export both
/// call this, which is what makes them match.
/// </summary>
public sealed class Compositor(RecordingProject project, IReadOnlyList<CursorSample>? cursor = null, IReadOnlyDictionary<int, PointerPicture>? pointers = null)
{
    private readonly EditorEvent[] _events = project.Events.OrderBy(e => e.Start).ToArray();
    private static readonly TimeSpan Ripple = TimeSpan.FromMilliseconds(450);
    private static readonly SKTypeface Font = LoadFont();
    private static SKTypeface LoadFont()
    {
        using var s = typeof(Compositor).Assembly.GetManifestResourceStream("label.ttf");
        return (s is null ? null : SKTypeface.FromStream(s)) ?? SKTypeface.FromFamilyName(null, SKFontStyle.Bold) ?? SKTypeface.Default;
    }

    public CameraView ViewAt(TimeSpan t) => Camera.At(_events, t, cursor);

    /// <summary>True when the recorded frame can be used exactly as it is.</summary>
    public bool IsUntouched(TimeSpan t) => !CameraFeed.Has(project) && Untouched(t);
    private bool Untouched(TimeSpan t) => project.Frame.IsPlain && ViewAt(t).IsFull && !_events.Any(e => Visible(e, t)) && PointerAt(t) is null;

    /// <summary>The redrawn pointer at a moment, or null when there is none to draw.</summary>
    public Pointer.State? PointerAt(TimeSpan t) => project.PointerRedrawn && cursor is { Count: > 0 } ? Pointer.At(cursor, project.Pointer, t.TotalSeconds, _clicks) : null;
    private readonly double[] _clicks = project.Events.OfType<ClickEvent>().Select(c => c.Start.TotalSeconds).Order().ToArray();
    private bool Visible(EditorEvent e, TimeSpan t) => e switch
    {
        AnnotationEvent a => a.IsActiveAt(t),
        CaptionEvent c => project.BurnCaptions && c.IsActiveAt(t) && !string.IsNullOrWhiteSpace(c.Text),
        ClickEvent c => project.ShowClicks && t >= c.Start && t < c.Start + Ripple,
        KeyEvent k => project.ShowKeys && k.IsActiveAt(t) && k.Keys.Length > 0,
        _ => false
    };

    /// <summary>
    /// Draws the finished picture at width × height: the background and frame if there are any, and the recording
    /// with its zoom, markup and pointer inside.
    /// </summary>
    public void Draw(SKCanvas canvas, SKBitmap source, int width, int height, TimeSpan t, bool ignoreZoom = false, Guid? withoutFade = null, bool plain = false, SKBitmap? camera = null)
    {
        if (project.Frame.IsPlain || plain)
        {
            DrawContent(canvas, source, width, height, t, ignoreZoom, withoutFade);
            // Guide screenshots ("plain") leave the camera out: they show the steps.
            if (!plain && camera is not null && CameraFeed.Place(project, 0, 0, width, height, t) is { } spot) CameraFeed.Draw(canvas, project, camera, spot);
            DrawCaptions(canvas, width, height, t);
            return;
        }
        var box = Framing.Content(project, width, height);
        var rect = SKRect.Create((float)box.X, (float)box.Y, (float)box.Width, (float)box.Height);
        var round = project.Frame.Backdrop == Backdrop.None ? 0 : (float)(Math.Clamp(project.Frame.Corners, 0, 0.1) * Math.Min(width, height));
        // The backdrop and shadow never change, so they're drawn once and copied: the shadow's blur is the slowest part.
        canvas.DrawImage(Underlay(width, height, rect, round), 0, 0);
        canvas.Save();
        canvas.ClipRoundRect(new SKRoundRect(rect, round), antialias: true);
        canvas.Translate(rect.Left, rect.Top);
        DrawContent(canvas, source, Math.Max(1, (int)Math.Round(box.Width)), Math.Max(1, (int)Math.Round(box.Height)), t, ignoreZoom, withoutFade);
        canvas.Restore();
        if (camera is not null && CameraFeed.Place(project, box.X, box.Y, box.Width, box.Height, t) is { } bubble) CameraFeed.Draw(canvas, project, camera, bubble);
        DrawCaptions(canvas, width, height, t);
    }

    private readonly object _underLock = new();
    private SKImage? _under;

    /// <summary>The backdrop with the shadow on it, at this size, made the first time it's needed.</summary>
    private SKImage Underlay(int width, int height, SKRect rect, float round)
    {
        lock (_underLock)
        {
            if (_under is { } u && u.Width == width && u.Height == height) return u;
            using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque));
            var canvas = surface.Canvas;
            DrawBackdrop(canvas, width, height);
            if (project.Frame.Shadow && project.Frame.Backdrop != Backdrop.None)
            {
                using var shadow = new SKPaint { IsAntialias = true, Color = SKColors.Black.WithAlpha(110), MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, height * 0.018f) };
                canvas.DrawRoundRect(SKRect.Create(rect.Left, rect.Top + height * 0.012f, rect.Width, rect.Height), round, round, shadow);
            }
            canvas.Flush();
            // The old one isn't disposed here: another thread could still be drawing it. Skia frees it when it's collected.
            return _under = surface.Snapshot().ToRasterImage(true);
        }
    }

    private void DrawBackdrop(SKCanvas canvas, int width, int height)
    {
        var f = project.Frame;
        var full = SKRect.Create(0, 0, width, height);
        if (f.Backdrop == Backdrop.Wallpaper)
        {
            var colors = Framing.Wallpapers[Math.Clamp(f.Wallpaper, 0, Framing.Wallpapers.Length - 1)].Colors.Select(SKColor.Parse).ToArray();
            using var paint = new SKPaint { Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(width, height), colors, SKShaderTileMode.Clamp), IsDither = true };
            canvas.DrawRect(full, paint);
            // A soft light in one corner so the gradient doesn't look flat.
            using var glow = new SKPaint { Shader = SKShader.CreateRadialGradient(new SKPoint(width * 0.2f, height * 0.1f), Math.Max(width, height) * 0.7f, [SKColors.White.WithAlpha(46), SKColors.White.WithAlpha(0)], SKShaderTileMode.Clamp), IsDither = true };
            canvas.DrawRect(full, glow);
        }
        else canvas.DrawColor(f.Backdrop == Backdrop.Color && SKColor.TryParse(f.Color, out var c) ? c : SKColors.Black, SKBlendMode.Src);
    }

    private void DrawContent(SKCanvas canvas, SKBitmap source, int width, int height, TimeSpan t, bool ignoreZoom, Guid? withoutFade)
    {
        var view = ignoreZoom ? CameraView.Full : ViewAt(t);
        var start = canvas.TotalMatrix;
        canvas.Save();
        // Everything is drawn in output pixels of the un-zoomed picture, then the camera is applied to all of it.
        canvas.Scale((float)view.Scale);
        canvas.Translate((float)(-(view.X - 0.5 / view.Scale) * width), (float)(-(view.Y - 0.5 / view.Scale) * height));
        var full = new SKRect(0, 0, width, height);
        DrawPicture(canvas, source, width, height, view, start);

        // Redactions first, so that boxes and labels can sit on top of them.
        foreach (var a in _events.OfType<AnnotationEvent>().Where(a => a.IsRedaction && a.IsActiveAt(t))) DrawRedaction(canvas, source, a.At(t), width, height);
        foreach (var a in _events.OfType<AnnotationEvent>().Where(a => a.Shape == AnnotationShape.Spotlight && a.IsActiveAt(t))) DrawShape(canvas, a.At(t), width, height, t, a.Id != withoutFade, 0);
        foreach (var a in _events.OfType<AnnotationEvent>().Where(a => !a.IsRedaction && a.Shape != AnnotationShape.Spotlight && a.IsActiveAt(t)))
            DrawShape(canvas, a.At(t), width, height, t, a.Id != withoutFade, a.Shape == AnnotationShape.Step ? Steps.Number(_events, a) : 0);
        if (project.ShowClicks)
            foreach (var c in _events.OfType<ClickEvent>().Where(c => Visible(c, t)))
            {
                var p = (float)((t - c.Start) / Ripple);
                using var ring = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = height * 0.004f, Color = SKColor.Parse("#FFC83D").WithAlpha((byte)(230 * (1 - p))) };
                canvas.DrawCircle((float)(c.X * width), (float)(c.Y * height), height * (0.008f + 0.03f * p), ring);
            }
        // The pointer last, on top of the markup, inside the camera: zooming in enlarges a sharp drawing.
        if (PointerAt(t) is { } pointer)
        {
            canvas.Save();
            canvas.Translate((float)(pointer.X * width), (float)(pointer.Y * height));
            var k = (float)(project.PointerPixels / 32 * height / Math.Max(1, project.Height) * project.Pointer.Size * pointer.Scale);
            canvas.Scale(k);
            PointerArt.Draw(canvas, pointer.Shape, pointers, project.Pointer.Look, (byte)Math.Round(255 * pointer.Opacity));
            canvas.Restore();
        }
        canvas.Restore();
    }

    /// <summary>Captions belong to the finished picture, so the camera does not move them.</summary>
    private void DrawCaptions(SKCanvas canvas, int width, int height, TimeSpan t)
    {
        var caption = _events.OfType<CaptionEvent>().LastOrDefault(c => Visible(c, t));
        if (caption is not null) DrawCaption(canvas, caption.Text, width, height);
        if (_events.OfType<KeyEvent>().LastOrDefault(k => Visible(k, t)) is { } keys) DrawKeys(canvas, keys, width, height, t, top: caption is not null);
    }

    /// <summary>
    /// A shortcut as keycaps, like Cap and Screen Studio show them: one dark key per part, along the bottom
    /// (or the top while a caption is showing), easing in and out.
    /// </summary>
    private static void DrawKeys(SKCanvas canvas, KeyEvent k, int width, int height, TimeSpan t, bool top)
    {
        var parts = k.Keys.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (k.Keys.EndsWith("++")) parts = [.. parts, "+"];
        if (parts.Length == 0) return;
        var shown = Math.Clamp(Math.Min((t - k.Start).TotalSeconds / 0.12, (k.End - t).TotalSeconds / 0.2), 0, 1);
        var eased = shown * shown * (3 - 2 * shown);
        var alpha = (byte)Math.Round(255 * eased);
        var size = Math.Min(height * 0.036f, width * 0.04f);
        using var text = new SKPaint { Typeface = Font, TextSize = size, IsAntialias = true, SubpixelText = true, Color = SKColors.White.WithAlpha(alpha) };
        var pad = size * 0.55f; var gap = size * 0.35f; var keyHeight = size * 1.75f; var corner = size * 0.32f;
        var widths = parts.Select(p => Math.Max(keyHeight, text.MeasureText(p) + 2 * pad)).ToArray();
        var total = widths.Sum() + gap * (parts.Length - 1);
        var x = (width - total) / 2;
        var margin = height * 0.07f;
        var rise = (float)(1 - eased) * size * 0.5f;
        var y = top ? margin - rise : height - margin - keyHeight + rise;
        using var face = new SKPaint { IsAntialias = true, Color = new SKColor(24, 24, 28).WithAlpha((byte)(alpha * 0.92)) };
        using var edge = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = Math.Max(1, size * 0.05f), Color = SKColors.White.WithAlpha((byte)(alpha * 0.2)) };
        using var under = new SKPaint { IsAntialias = true, Color = SKColors.Black.WithAlpha((byte)(alpha * 0.55)) };
        for (var i = 0; i < parts.Length; i++)
        {
            var r = SKRect.Create(x, y, widths[i], keyHeight);
            canvas.DrawRoundRect(SKRect.Create(r.Left, r.Top + size * 0.12f, r.Width, r.Height), corner, corner, under); // the key's depth
            canvas.DrawRoundRect(r, corner, corner, face);
            canvas.DrawRoundRect(r, corner, corner, edge);
            var tw = text.MeasureText(parts[i]);
            canvas.DrawText(parts[i], r.MidX - tw / 2, r.MidY + size * 0.36f, text);
            x += widths[i] + gap;
        }
    }

    /// <summary>
    /// The recording, through the camera. The visible part is taken straight from the full-size frame and resized
    /// once. When that means enlarging, it uses bicubic resampling and then sharpens a little more the further in
    /// the camera is, the way Cap and Screen Studio keep zoomed-in text crisp.
    /// </summary>
    private static void DrawPicture(SKCanvas canvas, SKBitmap source, int width, int height, CameraView view, SKMatrix start)
    {
        var full = new SKRect(0, 0, width, height);
        // How many output pixels each source pixel becomes: above 1 is enlarging.
        var enlarge = width * view.Scale / source.Width;
        if (enlarge <= 1.01)
        {
            // Down to half size, smooth (bilinear) sampling looks the same as mipmaps and skips building them every frame.
            var quality = Math.Abs(enlarge - 1) < 0.01 && view.IsFull ? SKFilterQuality.None : enlarge >= 0.5 ? SKFilterQuality.Low : SKFilterQuality.Medium;
            using var shrink = new SKPaint { FilterQuality = quality, BlendMode = SKBlendMode.Src };
            canvas.DrawBitmap(source, full, shrink);
            return;
        }
        // The part of the frame that is visible, in source pixels.
        var x0 = (view.X - 0.5 / view.Scale) * source.Width; var y0 = (view.Y - 0.5 / view.Scale) * source.Height;
        var visible = new SKRect((float)x0, (float)y0, (float)(x0 + source.Width / view.Scale), (float)(y0 + source.Height / view.Scale));
        canvas.Save();
        canvas.SetMatrix(start); // the place the picture goes, without the camera (which the visible part already accounts for)
        var sharpen = Sharpening(enlarge);
        using var paint = new SKPaint { FilterQuality = SKFilterQuality.High, BlendMode = SKBlendMode.Src };
        if (sharpen <= 0) canvas.DrawBitmap(source, visible, new SKRect(0, 0, width, height), paint);
        else
        {
            // Enlarged, then sharpened here rather than with Skia's convolution filter, which took longer than the
            // enlarging itself. Same kernel; the picture's own edges are left as they are.
            var (scaled, sharp) = Scratch(width, height);
            using (var c = new SKCanvas(scaled)) c.DrawBitmap(source, visible, new SKRect(0, 0, width, height), paint);
            Sharpen(scaled, sharp, sharpen);
            using var copy = new SKPaint { BlendMode = SKBlendMode.Src };
            canvas.DrawBitmap(sharp, new SKRect(0, 0, width, height), copy);
        }
        canvas.Restore();
    }

    [ThreadStatic] private static SKBitmap? _scaled, _sharp;
    private static (SKBitmap, SKBitmap) Scratch(int width, int height)
    {
        if (_scaled is null || _scaled.Width != width || _scaled.Height != height)
        {
            _scaled?.Dispose(); _sharp?.Dispose();
            var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            _scaled = new SKBitmap(info); _sharp = new SKBitmap(info);
        }
        return (_scaled, _sharp!);
    }

    /// <summary>
    /// The 3×3 sharpening kernel (centre 1 + 4a, the four sides −a), on whole rows at once. Fixed point in 64ths;
    /// the picture is opaque, so alpha comes out 255 by the same sum. The outermost pixels are copied as they are.
    /// </summary>
    public static unsafe void Sharpen(SKBitmap from, SKBitmap to, float amount)
    {
        int w = from.Width, h = from.Height, row = from.RowBytes;
        var k = (ushort)Math.Clamp(Math.Round(amount * 64), 0, 40);
        var src = (byte*)from.GetPixels(); var dst = (byte*)to.GetPixels();
        Buffer.MemoryCopy(src, dst, (long)row * h, (long)row * h);
        if (k == 0 || w < 3 || h < 3) return;
        var n = System.Numerics.Vector<byte>.Count;
        var centre = new System.Numerics.Vector<ushort>((ushort)(64 + 4 * k)); var side = new System.Numerics.Vector<ushort>(k);
        var half = new System.Numerics.Vector<ushort>(32); var top = new System.Numerics.Vector<ushort>(255 << 6);
        var end = w * 4 - 4 - n; // the last vector stops a pixel short of the right edge
        if (end < 4) return;
        for (var y = 1; y < h - 1; y++)
        {
            byte* up = src + (y - 1) * row, here = src + y * row, down = src + (y + 1) * row, o = dst + y * row;
            for (var x = 4; ; x += n)
            {
                if (x > end) { if (x - n == end) break; x = end; } // one more, overlapping, so the right-hand pixels are done too
                var c = System.Runtime.CompilerServices.Unsafe.ReadUnaligned<System.Numerics.Vector<byte>>(here + x);
                var l = System.Runtime.CompilerServices.Unsafe.ReadUnaligned<System.Numerics.Vector<byte>>(here + x - 4);
                var r = System.Runtime.CompilerServices.Unsafe.ReadUnaligned<System.Numerics.Vector<byte>>(here + x + 4);
                var u = System.Runtime.CompilerServices.Unsafe.ReadUnaligned<System.Numerics.Vector<byte>>(up + x);
                var d = System.Runtime.CompilerServices.Unsafe.ReadUnaligned<System.Numerics.Vector<byte>>(down + x);
                System.Numerics.Vector.Widen(c, out var c0, out var c1);
                System.Numerics.Vector.Widen(l, out var l0, out var l1);
                System.Numerics.Vector.Widen(r, out var r0, out var r1);
                System.Numerics.Vector.Widen(u, out var u0, out var u1);
                System.Numerics.Vector.Widen(d, out var d0, out var d1);
                var p0 = c0 * centre; var m0 = (l0 + r0 + u0 + d0) * side;
                var p1 = c1 * centre; var m1 = (l1 + r1 + u1 + d1) * side;
                // Below zero is black, above 255 is white.
                var v0 = (System.Numerics.Vector.Min(p0 - System.Numerics.Vector.Min(p0, m0), top) + half) >> 6;
                var v1 = (System.Numerics.Vector.Min(p1 - System.Numerics.Vector.Min(p1, m1), top) + half) >> 6;
                System.Runtime.CompilerServices.Unsafe.WriteUnaligned(o + x, System.Numerics.Vector.Narrow(System.Numerics.Vector.Min(v0, new System.Numerics.Vector<ushort>(255)), System.Numerics.Vector.Min(v1, new System.Numerics.Vector<ushort>(255))));
            }
        }
    }

    /// <summary>No sharpening at 1×, rising to a gentle amount by 2× and more; never strong enough to ring.</summary>
    public static float Sharpening(double enlarge) => (float)Math.Clamp((enlarge - 1.15) * 0.3, 0, 0.32);
    private static float[] Kernel(float a) => [0, -a, 0, -a, 1 + 4 * a, -a, 0, -a, 0];

    private static void DrawCaption(SKCanvas canvas, string text, int width, int height)
    {
        using var paint = new SKPaint { Typeface = Font, TextSize = Math.Min(height * 0.042f, width * 0.034f), IsAntialias = true, SubpixelText = true, Color = SKColors.White, TextAlign = SKTextAlign.Center };
        var lines = new List<string>();
        foreach (var paragraph in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = "";
            foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.Length > 0 && paint.MeasureText(line + " " + word) > width * 0.76f) { lines.Add(line); line = word; }
                else line = line.Length == 0 ? word : line + " " + word;
            }
            if (line.Length > 0) lines.Add(line);
        }
        if (lines.Count == 0) return;
        var step = paint.TextSize * 1.3f; var pad = paint.TextSize * 0.45f;
        var w = lines.Max(paint.MeasureText) / 2 + pad * 1.6f; var bottom = height * 0.95f; var top = bottom - lines.Count * step - pad * 1.4f;
        using var back = new SKPaint { IsAntialias = true, Color = new SKColor(0, 0, 0, 190) };
        canvas.DrawRoundRect(new SKRect(width / 2f - w, top, width / 2f + w, bottom), pad, pad, back);
        for (var i = 0; i < lines.Count; i++)
            canvas.DrawText(lines[i], width / 2f, top + pad * 0.7f + (i + 0.5f) * step - (paint.FontMetrics.Ascent + paint.FontMetrics.Descent) / 2, paint);
    }

    public static SKRect RectOf(AnnotationEvent a, float w, float h)
    {
        var r = new SKRect((float)(a.X * w), (float)(a.Y * h), (float)((a.X + a.Width) * w), (float)((a.Y + a.Height) * h));
        return r.Standardized;
    }

    private static void DrawRedaction(SKCanvas canvas, SKBitmap source, AnnotationEvent a, int w, int h)
    {
        // Grow to whole pixels so no sliver of the original shows at the edge. Redactions never fade.
        var r = RectOf(a, w, h); r = new SKRect(MathF.Floor(r.Left), MathF.Floor(r.Top), MathF.Ceiling(r.Right), MathF.Ceiling(r.Bottom));
        if (a.Shape == AnnotationShape.Mask)
        {
            using var solid = new SKPaint { Color = ColorOf(a) };
            canvas.DrawRect(r, solid);
            return;
        }
        float sx = (float)source.Width / w, sy = (float)source.Height / h;
        var from = SKRectI.Ceiling(new SKRect(r.Left * sx, r.Top * sy, r.Right * sx, r.Bottom * sy));
        if (!from.IntersectsWith(new SKRectI(0, 0, source.Width, source.Height))) return;
        from.Intersect(new SKRectI(0, 0, source.Width, source.Height));
        var block = Math.Max(4, source.Height / (a.Shape == AnnotationShape.Blur ? 54 : 45));
        // Both styles first throw the detail away by averaging big blocks; blur then smooths the blocks.
        using var small = new SKBitmap(Math.Max(1, from.Width / block), Math.Max(1, from.Height / block), SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var region = new SKBitmap();
        if (!source.ExtractSubset(region, from)) return;
        Average(region, small);
        using var paint = new SKPaint { FilterQuality = a.Shape == AnnotationShape.Blur ? SKFilterQuality.High : SKFilterQuality.None };
        canvas.Save();
        canvas.ClipRect(r);
        canvas.DrawBitmap(small, r, paint);
        canvas.Restore();
    }

    private static unsafe void Average(SKBitmap from, SKBitmap to)
    {
        var src = (byte*)from.GetPixels(); var dst = (byte*)to.GetPixels();
        for (var y = 0; y < to.Height; y++)
            for (var x = 0; x < to.Width; x++)
            {
                int x0 = x * from.Width / to.Width, x1 = Math.Max(x0 + 1, (x + 1) * from.Width / to.Width);
                int y0 = y * from.Height / to.Height, y1 = Math.Max(y0 + 1, (y + 1) * from.Height / to.Height);
                long b = 0, g = 0, r = 0; var n = (x1 - x0) * (y1 - y0);
                for (var j = y0; j < y1; j++)
                {
                    var p = src + j * from.RowBytes + x0 * 4;
                    for (var i = x0; i < x1; i++, p += 4) { b += p[0]; g += p[1]; r += p[2]; }
                }
                var o = dst + y * to.RowBytes + x * 4;
                o[0] = (byte)(b / n); o[1] = (byte)(g / n); o[2] = (byte)(r / n); o[3] = 255;
            }
    }

    private static SKColor ColorOf(AnnotationEvent a) => SKColor.TryParse(a.Color, out var c) ? c : SKColors.Red;

    private static void DrawShape(SKCanvas canvas, AnnotationEvent a, int w, int h, TimeSpan t, bool fades, int number)
    {
        const double fade = 0.18;
        var alpha = a.Animate && fades ? Math.Clamp(Math.Min((t - a.Start).TotalSeconds, (a.End - t).TotalSeconds) / fade + 0.15, 0, 1) : 1;
        var opacity = (byte)Math.Round(255 * alpha);
        var color = ColorOf(a).WithAlpha(opacity);
        var line = (float)(a.Thickness * h / 1080);
        var r = RectOf(a, w, h);
        using var stroke = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = line, Color = color, StrokeJoin = SKStrokeJoin.Round, StrokeCap = SKStrokeCap.Round };
        using var fill = new SKPaint { IsAntialias = true, Color = color };
        switch (a.Shape)
        {
            case AnnotationShape.Rectangle or AnnotationShape.Circle:
                void Draw(SKPaint paint) { if (a.Shape == AnnotationShape.Circle) canvas.DrawOval(r, paint); else canvas.DrawRoundRect(r, line, line, paint); }
                if (a.Style == BoxStyle.Highlight)
                {
                    // A highlighter: see-through colour laid over the picture, no outline.
                    using var marker = new SKPaint { IsAntialias = true, Color = color.WithAlpha((byte)(opacity * 0.38)), BlendMode = SKBlendMode.Multiply };
                    Draw(marker);
                    break;
                }
                if (a.Style == BoxStyle.Tinted) { using var tint = new SKPaint { IsAntialias = true, Color = color.WithAlpha((byte)(opacity * 0.16)) }; Draw(tint); }
                Draw(stroke);
                break;
            case AnnotationShape.Arrow:
                var from = new SKPoint((float)(a.X * w), (float)(a.Y * h));
                var to = new SKPoint((float)((a.X + a.Width) * w), (float)((a.Y + a.Height) * h));
                var d = to - from; var length = d.Length;
                if (length < 1) break;
                d = new SKPoint(d.X / length, d.Y / length);
                var head = Math.Min(length, line * 4.5f);
                var neck = new SKPoint(to.X - d.X * head, to.Y - d.Y * head);
                stroke.StrokeCap = SKStrokeCap.Butt;
                canvas.DrawLine(from, new SKPoint(neck.X + d.X, neck.Y + d.Y), stroke);
                using (var path = new SKPath())
                {
                    path.MoveTo(to); path.LineTo(neck.X - d.Y * head * 0.6f, neck.Y + d.X * head * 0.6f); path.LineTo(neck.X + d.Y * head * 0.6f, neck.Y - d.X * head * 0.6f); path.Close();
                    canvas.DrawPath(path, fill);
                }
                break;
            case AnnotationShape.Spotlight:
                using (var outside = new SKPath { FillType = SKPathFillType.EvenOdd })
                {
                    outside.AddRect(new SKRect(-w, -h, 2 * w, 2 * h)); outside.AddRoundRect(r, h * 0.01f, h * 0.01f);
                    fill.Color = new SKColor(0, 0, 0, (byte)(165 * alpha));
                    canvas.DrawPath(outside, fill);
                }
                break;
            case AnnotationShape.Step:
                var radius = Math.Max(Math.Min(r.Width, r.Height) / 2, h * 0.012f);
                if (Steps.Label(a) is { } said) DrawCallout(canvas, said, r.MidX, r.MidY, radius, w, h, color, opacity);
                using (var ring = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = radius * 0.14f, Color = SKColors.White.WithAlpha((byte)(opacity * 0.9)) })
                    canvas.DrawCircle(r.MidX, r.MidY, radius, ring); // stays visible on any background
                canvas.DrawCircle(r.MidX, r.MidY, radius, fill);
                var digits = Math.Max(1, number).ToString();
                DrawText(canvas, digits, r.MidX, r.MidY, radius * (digits.Length > 1 ? 1.0f : 1.2f), ReadableOn(color).WithAlpha(opacity), center: true);
                break;
            case AnnotationShape.Text:
                DrawLabel(canvas, a, r, color, opacity);
                break;
        }
    }

    /// <summary>A step's label: a pill reaching out from its number, to the right unless that runs off the picture.</summary>
    private static void DrawCallout(SKCanvas canvas, string text, float cx, float cy, float radius, int w, int h, SKColor color, byte opacity)
    {
        using var paint = new SKPaint { Typeface = Font, TextSize = radius * 0.95f, IsAntialias = true, SubpixelText = true };
        var width = Math.Min(paint.MeasureText(text), w * 0.45f);
        while (paint.MeasureText(text) > width && text.Length > 2) text = text[..^2] + "…";
        var pad = radius * 0.55f;
        var length = radius + pad + width + pad;
        var right = cx + length <= w - radius * 0.3f;
        var pill = right ? new SKRect(cx, cy - radius * 0.78f, cx + length, cy + radius * 0.78f) : new SKRect(cx - length, cy - radius * 0.78f, cx, cy + radius * 0.78f);
        using var back = new SKPaint { IsAntialias = true, Color = color.WithAlpha((byte)(opacity * 0.94)) };
        canvas.DrawRoundRect(pill, pill.Height / 2, pill.Height / 2, back);
        paint.Color = ReadableOn(color).WithAlpha(opacity);
        var x = right ? cx + radius + pad : cx - radius - pad - width;
        canvas.DrawText(text, x, cy + paint.TextSize * 0.36f, paint);
    }

    private static SKColor ReadableOn(SKColor c) => c.Red * 0.299 + c.Green * 0.587 + c.Blue * 0.114 > 150 ? SKColors.Black : SKColors.White;

    /// <summary>A filled label; the text is as large as fits inside the drawn box.</summary>
    private static void DrawLabel(SKCanvas canvas, AnnotationEvent a, SKRect r, SKColor color, byte opacity)
    {
        var lines = (string.IsNullOrWhiteSpace(a.Text) ? "Text" : a.Text).Split('\n');
        using var background = new SKPaint { IsAntialias = true, Color = color };
        canvas.DrawRoundRect(r, r.Height * 0.12f, r.Height * 0.12f, background);
        using var measure = new SKPaint { Typeface = Font, TextSize = 100 };
        var widest = Math.Max(1, lines.Max(measure.MeasureText));
        var size = Math.Min(r.Height * 0.8f / (lines.Length * 1.2f), r.Width * 0.9f * 100 / widest);
        for (var i = 0; i < lines.Length; i++)
            DrawText(canvas, lines[i], r.MidX, r.MidY + (i - (lines.Length - 1) / 2f) * size * 1.2f, size, ReadableOn(color).WithAlpha(opacity), center: true);
    }

    private static void DrawText(SKCanvas canvas, string text, float x, float y, float size, SKColor color, bool center)
    {
        using var paint = new SKPaint { Typeface = Font, TextSize = size, IsAntialias = true, SubpixelText = true, Color = color, TextAlign = center ? SKTextAlign.Center : SKTextAlign.Left };
        canvas.DrawText(text, x, y - (paint.FontMetrics.Ascent + paint.FontMetrics.Descent) / 2, paint);
    }
}
