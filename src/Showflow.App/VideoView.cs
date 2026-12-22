using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Showflow.Core;
using Showflow.Media;
using Showflow.Media.Playback;
using SkiaSharp;

namespace Showflow.App;

/// <summary>Shows the finished picture and lets markup be drawn, moved and resized directly on it.</summary>
internal sealed class VideoView : Control
{
    private readonly EditHistory _edit;
    private readonly IReadOnlyList<CursorSample>? _cursor;
    private PreviewFrame? _frame;
    private WriteableBitmap? _bitmap;
    /// <summary>Pointer pictures saved with the recording.</summary>
    public IReadOnlyDictionary<int, PointerPicture>? Pointers { get; set; }
    private Point? _dragFrom;     // in recording coordinates, 0..1
    private EditorEvent? _dragged; // as it was when the drag began
    private int _handle = -1;
    private Rect? _drawing;
    private Point _drawEnd;

    public string? Tool { get; set; }
    public Guid? Selected { get; set; }
    public bool Playing { get; set; }
    public event Action<Guid?>? SelectionRequested;
    /// <summary>A shape was drawn: tool, start and end in recording coordinates.</summary>
    public event Action<string, Point, Point>? Drawn;

    public VideoView(EditHistory edit, IReadOnlyList<CursorSample>? cursor) { (_edit, _cursor) = (edit, cursor); ClipToBounds = true; Focusable = true; }

    private EditorEvent? SelectedEvent => Selected is { } id ? _edit.Current.Events.FirstOrDefault(e => e.Id == id) : null;
    /// <summary>While a zoom is being placed, the whole picture is shown with the zoomed area outlined.</summary>
    private bool EditingZoom => !Playing && (Tool == "Zoom" || SelectedEvent is ZoomEvent);

    public void Show(PreviewFrame f) { _frame = f; Compose(); }
    protected override void OnSizeChanged(SizeChangedEventArgs e) { base.OnSizeChanged(e); Compose(); }
    public TimeSpan ShownTime => _frame?.Time ?? TimeSpan.Zero;

    public unsafe void Compose()
    {
        if (_frame is not { } f) return;
        // The finished picture's own shape, which a background or a square or tall video changes.
        // Drawn only as big as the screen shows it (frames can be 1440p or more), but never below 720 lines.
        var shown = (int)Math.Ceiling(Bounds.Height * (VisualRoot?.RenderScaling ?? 1));
        var height = Math.Min(f.Height, Math.Max(720, shown)) & ~1;
        var (ow, oh) = _edit.Current.Frame.IsPlain ? (Math.Max(2, (int)Math.Round((double)f.Width * height / f.Height) & ~1), height) : Framing.Size(_edit.Current, height);
        // A new bitmap size only when needed; the old one may still be on its way to the screen.
        if (_bitmap is null || _bitmap.PixelSize != new PixelSize(ow, oh))
            _bitmap = new WriteableBitmap(new PixelSize(ow, oh), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using (var fb = _bitmap.Lock())
            fixed (byte* raw = f.Pixels)
            {
                using var source = new SKBitmap();
                source.InstallPixels(new SKImageInfo(f.Width, f.Height, SKColorType.Bgra8888, SKAlphaType.Opaque), (nint)raw);
                using var surface = SKSurface.Create(new SKImageInfo(ow, oh, SKColorType.Bgra8888, SKAlphaType.Opaque), fb.Address, fb.RowBytes);
                using var camera = CameraFeed.Picture(_edit.Current, f.Pixels, f.Width, f.Height);
                new Compositor(_edit.Current, _cursor, Pointers).Draw(surface.Canvas, source, ow, oh, f.Time, EditingZoom, Playing ? null : Selected, camera: camera);
                surface.Canvas.Flush();
            }
        InvalidateVisual();
    }

    /// <summary>Where the finished picture is shown, background and all.</summary>
    private Rect Output()
    {
        var p = _edit.Current;
        if (p.Width == 0 || Bounds.Width < 1) return default;
        var (ow, oh) = Framing.Size(p, 1080);
        var s = Math.Min(Bounds.Width / ow, Bounds.Height / oh);
        return new Rect(Bounds.Size).CenterRect(new Rect(0, 0, ow * s, oh * s));
    }
    /// <summary>Where the recording itself is shown: drawing and dragging map to this.</summary>
    private Rect Picture()
    {
        var o = Output();
        var b = Framing.Content(_edit.Current, o.Width, o.Height);
        return new Rect(o.X + b.X, o.Y + b.Y, b.Width, b.Height);
    }
    private CameraView View => EditingZoom || _frame is null ? CameraView.Full : Camera.At(_edit.Current.Events, _frame.Time, _cursor);
    private Point ToRecording(Point screen)
    {
        var (r, v) = (Picture(), View);
        return new((screen.X - r.X) / r.Width / v.Scale + v.X - 0.5 / v.Scale, (screen.Y - r.Y) / r.Height / v.Scale + v.Y - 0.5 / v.Scale);
    }
    private Point ToScreen(double x, double y)
    {
        var (r, v) = (Picture(), View);
        return new(r.X + (x - v.X + 0.5 / v.Scale) * v.Scale * r.Width, r.Y + (y - v.Y + 0.5 / v.Scale) * v.Scale * r.Height);
    }

    private static Rect Area(ZoomEvent z) { var v = new CameraView(z.CenterX, z.CenterY, z.Scale).Clamped(); return new(v.X - 0.5 / v.Scale, v.Y - 0.5 / v.Scale, 1 / v.Scale, 1 / v.Scale); }
    /// <summary>Corner handles; an arrow only has its two ends.</summary>
    private Point[] Handles(EditorEvent? e) => (e is AnnotationEvent moving ? moving.At(ShownTime) : e) switch
    {
        AnnotationEvent { Shape: AnnotationShape.Arrow } a => [new(a.X, a.Y), new(a.X + a.Width, a.Y + a.Height)],
        AnnotationEvent a => Corners(new Rect(a.X, a.Y, a.Width, a.Height)),
        ZoomEvent z => Corners(Area(z)),
        _ => []
    };
    private static Point[] Corners(Rect r) => [r.TopLeft, r.TopRight, r.BottomRight, r.BottomLeft];

    public override void Render(DrawingContext c)
    {
        c.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size)); // so that the area around the picture still takes clicks
        var r = Picture();
        if (_bitmap is not null)
            using (c.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality }))
                c.DrawImage(_bitmap, new Rect(_bitmap.Size), Output()); // a full-size paused frame shrinks to the view without shimmering text
        if (Playing) return;
        using var clip = c.PushClip(r.Inflate(6));
        var e = SelectedEvent;
        if (e is ZoomEvent z)
        {
            var a = Area(z); var box = new Rect(ToScreen(a.X, a.Y), ToScreen(a.Right, a.Bottom));
            c.DrawRectangle(new SolidColorBrush(Color.FromArgb(36, 255, 138, 31)), new Pen(Ui.Accent, 2), box);
        }
        else if (e is AnnotationEvent { Shape: not AnnotationShape.Arrow } selected && selected.IsActiveAt(ShownTime) && selected.At(ShownTime) is var n)
            c.DrawRectangle(null, new Pen(Brushes.White, 1, DashStyle.Dash), new Rect(ToScreen(n.X, n.Y), ToScreen(n.X + n.Width, n.Y + n.Height)));
        if (e is ZoomEvent || e?.IsActiveAt(ShownTime) == true)
            foreach (var h in Handles(e)) c.DrawEllipse(Brushes.White, new Pen(Ui.Accent, 2), ToScreen(h.X, h.Y), 5, 5);
        if (_drawing is not null && _dragFrom is { } from)
        {
            var pen = new Pen(Tool == "Zoom" ? Ui.Accent : Brushes.Red, 2);
            if (Tool == "Arrow") c.DrawLine(pen, ToScreen(from.X, from.Y), ToScreen(_drawEnd.X, _drawEnd.Y));
            else c.DrawRectangle(pen, new Rect(ToScreen(from.X, from.Y), ToScreen(_drawEnd.X, _drawEnd.Y)).Normalize());
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs a)
    {
        base.OnPointerPressed(a);
        Focus();
        if (Playing || _frame is null || !a.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var screen = a.GetPosition(this);
        var at = ToRecording(screen);
        a.Pointer.Capture(this); a.Handled = true;
        if (Tool is not null) { _dragFrom = _drawEnd = Clamp(at); _drawing = new Rect(); return; }
        // The camera bubble can be dragged anywhere on the picture (unless markup is selected under it).
        if (SelectedEvent is not AnnotationEvent && Bubble() is { } bubble && bubble.Contains(screen)) { _cameraGrab = screen - bubble.Center; return; }
        var current = SelectedEvent;
        var handles = Handles(current);
        _handle = current is ZoomEvent || current?.IsActiveAt(ShownTime) == true ? Array.FindIndex(handles, h => Point.Distance(ToScreen(h.X, h.Y), screen) < 11) : -1;
        if (_handle < 0)
        {
            // Topmost first; a selected zoom area can be dragged from anywhere inside it.
            var hit = _edit.Current.Events.OfType<AnnotationEvent>().Where(e => e.IsActiveAt(ShownTime)).Reverse().FirstOrDefault(e => Hit(e.At(ShownTime), at)) as EditorEvent
                      ?? (current is ZoomEvent z && Area(z).Contains(at) ? z : null);
            if (hit?.Id != Selected) SelectionRequested?.Invoke(hit?.Id);
            current = hit;
        }
        if (current is null) return;
        _dragged = current; _dragFrom = at;
    }
    private static Point Clamp(Point p) => new(Math.Clamp(p.X, 0, 1), Math.Clamp(p.Y, 0, 1));
    private static bool Hit(AnnotationEvent e, Point p)
    {
        if (e.Shape != AnnotationShape.Arrow) return new Rect(e.X, e.Y, e.Width, e.Height).Inflate(0.01).Contains(p);
        var d = new Vector(e.Width, e.Height); var len = d.X * d.X + d.Y * d.Y;
        var t = len == 0 ? 0 : Math.Clamp(((p.X - e.X) * d.X + (p.Y - e.Y) * d.Y) / len, 0, 1);
        return Point.Distance(p, new(e.X + t * d.X, e.Y + t * d.Y)) < 0.02;
    }

    /// <summary>Where the camera bubble is drawn on this view, if it shows now.</summary>
    private Rect? Bubble()
    {
        var r = Picture();
        return r.Width > 0 && _frame is not null && CameraFeed.Place(_edit.Current, r.X, r.Y, r.Width, r.Height, ShownTime) is { } b ? new Rect(b.Left, b.Top, b.Width, b.Height) : null;
    }
    private Point? _cameraGrab;

    protected override void OnPointerMoved(PointerEventArgs a)
    {
        if (_cameraGrab is { } grab && _edit.Current.Camera is { } cam)
        {
            var r = Picture(); var c = a.GetPosition(this) - grab;
            _edit.Apply(_edit.Current with { Camera = cam with { X = Math.Clamp((c.X - r.X) / r.Width, 0, 1), Y = Math.Clamp((c.Y - r.Y) / r.Height, 0, 1) } }, "camera-move");
            return;
        }
        base.OnPointerMoved(a);
        if (_dragFrom is not { } from) return;
        var at = ToRecording(a.GetPosition(this));
        if (_drawing is not null) { _drawEnd = Clamp(at); InvalidateVisual(); return; }
        var d = at - from;
        // A box that follows something is edited where it is now; moving it moves its whole path.
        var original = _dragged as AnnotationEvent;
        EditorEvent? next = (original is { Path: not null } ? original.At(ShownTime) : _dragged) switch
        {
            AnnotationEvent { Shape: AnnotationShape.Arrow } n when _handle == 0 => n with { X = n.X + d.X, Y = n.Y + d.Y, Width = n.Width - d.X, Height = n.Height - d.Y },
            AnnotationEvent { Shape: AnnotationShape.Arrow } n when _handle == 1 => n with { Width = n.Width + d.X, Height = n.Height + d.Y },
            AnnotationEvent n when _handle >= 0 => Resize(new Rect(n.X, n.Y, n.Width, n.Height), _handle, Clamp(at)) is var r ? n with { X = r.X, Y = r.Y, Width = r.Width, Height = r.Height } : null,
            AnnotationEvent n => n with { X = Math.Clamp(n.X + d.X, Math.Min(0, -n.Width), Math.Max(0, 1 - Math.Max(0, n.Width))), Y = Math.Clamp(n.Y + d.Y, Math.Min(0, -n.Height), Math.Max(0, 1 - Math.Max(0, n.Height))) },
            ZoomEvent z when _handle >= 0 => ResizeZoom(z, at),
            ZoomEvent z => new CameraView(z.CenterX + d.X, z.CenterY + d.Y, z.Scale).Clamped() is var v ? z with { CenterX = v.X, CenterY = v.Y, Automatic = false, FollowCursor = false } : null,
            _ => null
        };
        if (original is { Path: not null } && next is AnnotationEvent edited && original.At(ShownTime) is var shown)
            next = original.Shifted(edited.X - shown.X, edited.Y - shown.Y) with { Width = edited.Width, Height = edited.Height };
        if (next is not null) _edit.ReplaceEvent(next, "drag" + next.Id);
    }
    private static Rect Resize(Rect r, int corner, Point to)
    {
        var fixedCorner = Corners(r)[(corner + 2) % 4];
        var n = new Rect(fixedCorner, to).Normalize();
        return n.Width < 0.005 || n.Height < 0.005 ? n.WithWidth(Math.Max(0.005, n.Width)).WithHeight(Math.Max(0.005, n.Height)) : n;
    }
    private static ZoomEvent ResizeZoom(ZoomEvent z, Point to)
    {
        var v = new CameraView(z.CenterX, z.CenterY, z.Scale).Clamped();
        var half = Math.Max(Math.Abs(to.X - v.X), Math.Abs(to.Y - v.Y));
        return z with { CenterX = v.X, CenterY = v.Y, Scale = Math.Clamp(0.5 / Math.Max(0.01, half), 1.05, 6), Automatic = false };
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs a)
    {
        if (_cameraGrab is not null) { _cameraGrab = null; _edit.EndMerge(); a.Pointer.Capture(null); base.OnPointerReleased(a); return; }
        base.OnPointerReleased(a);
        if (_drawing is not null && _dragFrom is { } from && Tool is { } tool) { _drawing = null; _dragFrom = null; Drawn?.Invoke(tool, from, _drawEnd); }
        _dragFrom = null; _drawing = null; _dragged = null; _handle = -1;
        _edit.EndMerge();
        a.Pointer.Capture(null);
        InvalidateVisual();
    }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) { base.OnPointerCaptureLost(e); _dragFrom = null; _drawing = null; _dragged = null; _edit.EndMerge(); InvalidateVisual(); }
}
