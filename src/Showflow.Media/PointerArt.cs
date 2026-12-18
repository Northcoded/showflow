using System.Text.Json;
using Showflow.Core;
using SkiaSharp;

namespace Showflow.Media;

/// <summary>A pointer picture saved with a recording, for pointers that aren't one of the standard ones.</summary>
public sealed record PointerPicture(int Id, double HotX, double HotY, double PixelsPerUnit)
{
    /// <summary>The picture itself; loaded with <see cref="PointerArt.Load"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public SKBitmap? Bitmap { get; init; }
}

/// <summary>
/// Draws the pointer. The standard pointers are drawn as shapes, so they are sharp at any zoom and can take any
/// size or colour; anything else uses the picture saved while recording. All measures are in a 32-unit box: the
/// size of a pointer at 100% display scaling.
/// </summary>
public static class PointerArt
{
    public const string Folder = "cursors", Index = "cursors/shapes.json";

    /// <summary>Reads the pointer pictures saved with a recording. Missing or damaged ones are left out.</summary>
    public static IReadOnlyDictionary<int, PointerPicture> Load(string projectFolder)
    {
        var result = new Dictionary<int, PointerPicture>();
        try
        {
            var index = Path.Combine(projectFolder, Index);
            if (!File.Exists(index)) return result;
            foreach (var p in JsonSerializer.Deserialize<List<PointerPicture>>(File.ReadAllText(index)) ?? [])
            {
                var file = Path.Combine(projectFolder, Folder, $"{p.Id}.png");
                if (File.Exists(file) && SKBitmap.Decode(file) is { } b) result[p.Id] = p with { Bitmap = b };
            }
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        return result;
    }

    /// <summary>Saves the pointer pictures a recording used, next to it.</summary>
    public static void Save(string projectFolder, IEnumerable<(PointerPicture Shape, SKBitmap Bitmap)> pictures)
    {
        var list = pictures.ToList();
        if (list.Count == 0) return;
        Directory.CreateDirectory(Path.Combine(projectFolder, Folder));
        foreach (var (shape, bitmap) in list)
        {
            using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(Path.Combine(projectFolder, Folder, $"{shape.Id}.png"), data.ToArray());
        }
        File.WriteAllText(Path.Combine(projectFolder, Index), JsonSerializer.Serialize(list.Select(x => x.Shape)));
    }

    /// <summary>Draws a pointer with its hotspot at (0, 0); the canvas is already scaled to 32-unit pointers.</summary>
    public static void Draw(SKCanvas canvas, int shape, IReadOnlyDictionary<int, PointerPicture>? pictures, PointerLook look, byte alpha)
    {
        if (look == PointerLook.Dot)
        {
            // A soft circle where the pointer is: easy to follow, and it says "here" without a particular pointer.
            using var soft = new SKPaint { IsAntialias = true, Color = new SKColor(255, 216, 77).WithAlpha((byte)(alpha * 0.45)) };
            using var ring = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.6f, Color = new SKColor(20, 20, 22).WithAlpha((byte)(alpha * 0.55)) };
            canvas.DrawCircle(0, 0, 11, soft);
            canvas.DrawCircle(0, 0, 11, ring);
            return;
        }
        var light = look == PointerLook.Light;
        if (shape >= 100)
        {
            if (pictures?.GetValueOrDefault(shape) is { Bitmap: { } b } pic)
            {
                using var paint = new SKPaint { FilterQuality = SKFilterQuality.High, Color = SKColors.White.WithAlpha(alpha) };
                var k = (float)(1 / pic.PixelsPerUnit);
                canvas.DrawBitmap(b, SKRect.Create((float)(-pic.HotX * k), (float)(-pic.HotY * k), b.Width * k, b.Height * k), paint);
                return;
            }
            shape = 0; // its picture is missing: the arrow is better than nothing
        }
        var (path, hot) = Shape((PointerKind)shape);
        canvas.Save();
        canvas.Translate(-hot.X, -hot.Y);
        var (fill, edge) = light ? (SKColors.White, new SKColor(20, 20, 22)) : (new SKColor(20, 20, 22), SKColors.White);
        using (var shadow = new SKPaint { IsAntialias = true, Color = SKColors.Black.WithAlpha((byte)(alpha * 0.28)), MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 1.6f) })
        { canvas.Save(); canvas.Translate(0, 1.2f); canvas.DrawPath(path, shadow); canvas.Restore(); }
        using (var outline = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2.6f, StrokeJoin = SKStrokeJoin.Round, Color = edge.WithAlpha(alpha) })
            canvas.DrawPath(path, outline);
        using (var body = new SKPaint { IsAntialias = true, Color = fill.WithAlpha(alpha) })
            canvas.DrawPath(path, body);
        canvas.Restore();
    }

    private static readonly Dictionary<PointerKind, (SKPath, SKPoint)> Cache = [];
    private static (SKPath Path, SKPoint Hot) Shape(PointerKind kind)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(kind, out var c)) return c;
            var made = Make(kind);
            Cache[kind] = made;
            return made;
        }
    }

    private static SKPath Poly(params float[] xy)
    {
        var p = new SKPath();
        p.MoveTo(xy[0], xy[1]);
        for (var i = 2; i < xy.Length; i += 2) p.LineTo(xy[i], xy[i + 1]);
        p.Close();
        return p;
    }
    private static SKPath Union(params SKPath[] parts) => parts.Skip(1).Aggregate(parts[0], (a, b) => a.Op(b, SKPathOp.Union) ?? a);
    private static SKPath Round(float x, float y, float w, float h, float r) { var p = new SKPath(); p.AddRoundRect(SKRect.Create(x, y, w, h), r, r); return p; }
    private static SKPath Ring(float cx, float cy, float outer, float inner)
    {
        var p = new SKPath { FillType = SKPathFillType.EvenOdd };
        p.AddCircle(cx, cy, outer); p.AddCircle(cx, cy, inner);
        return p;
    }
    private static SKPath Rotated(SKPath p, float degrees, float cx = 16, float cy = 16) { var c = new SKPath(p); c.Transform(SKMatrix.CreateRotationDegrees(degrees, cx, cy)); return c; }

    /// <summary>A straight double-headed arrow along x, centred on (16, 16).</summary>
    private static SKPath DoubleArrow() => Poly(4, 16, 10, 10, 10, 14, 22, 14, 22, 10, 28, 16, 22, 22, 22, 18, 10, 18, 10, 22);

    private static (SKPath, SKPoint) Make(PointerKind kind) => kind switch
    {
        PointerKind.Text => (Union(Round(10.5f, 5, 11, 2.4f, 1.2f), Round(14.8f, 5, 2.4f, 22, 1.2f), Round(10.5f, 24.6f, 11, 2.4f, 1.2f)), new SKPoint(16, 16)),
        PointerKind.Hand => (Union(Round(10.5f, 2, 4.6f, 17, 2.3f), Round(14.6f, 10, 4.2f, 9, 2.1f), Round(18.4f, 11, 4.2f, 8.5f, 2.1f), Round(22.1f, 12.5f, 3.8f, 7.5f, 1.9f),
            Round(8.5f, 13.5f, 17.5f, 15, 5), Rotated(Round(4.6f, 15, 4.4f, 9.5f, 2.2f), -28, 6.8f, 19.8f)), new SKPoint(12.8f, 2)),
        PointerKind.Wait => (Ring(16, 16, 10, 5.5f), new SKPoint(16, 16)),
        PointerKind.Busy => (Union(Arrow(), Ring(23, 23, 6, 3)), new SKPoint(1, 1)),
        PointerKind.Crosshair => (Union(Round(15, 4, 2, 24, 1), Round(4, 15, 24, 2, 1)), new SKPoint(16, 16)),
        PointerKind.ResizeHorizontal => (DoubleArrow(), new SKPoint(16, 16)),
        PointerKind.ResizeVertical => (Rotated(DoubleArrow(), 90), new SKPoint(16, 16)),
        PointerKind.ResizeDiagonal => (Rotated(DoubleArrow(), 45), new SKPoint(16, 16)),
        PointerKind.ResizeOtherDiagonal => (Rotated(DoubleArrow(), -45), new SKPoint(16, 16)),
        PointerKind.Move => (Union(DoubleArrow(), Rotated(DoubleArrow(), 90)), new SKPoint(16, 16)),
        PointerKind.NotAllowed => (Union(Ring(16, 16, 11, 7.6f), Rotated(Round(5.5f, 14.4f, 21, 3.2f, 1.6f), 45)), new SKPoint(16, 16)),
        _ => (Arrow(), new SKPoint(1, 1)),
    };

    /// <summary>The ordinary arrow, tip at (1, 1).</summary>
    private static SKPath Arrow() => Poly(1, 1, 1, 23.5f, 6.6f, 18.4f, 10.3f, 27, 14, 25.4f, 10.4f, 17, 18, 17);
}
