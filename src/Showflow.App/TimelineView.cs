using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Showflow.Core;
using Showflow.Media;

namespace Showflow.App;

/// <summary>
/// The whole recording from left to right, with cut parts shown dimmed. Rows: ruler, markers, video, each
/// sound track, zooms, annotations.
/// </summary>
internal sealed class TimelineView : Control
{
    private const double Label = 96, Ruler = 22, Markers = 20, Video = 46, Sound = 34, Row = 24, Gap = 3;
    private readonly EditHistory _edit;
    private double _scale; // pixels per second; 0 = fit
    private double _scroll; // seconds at the left edge
    private List<(WriteableBitmap Image, double Time)> _thumbs = [];
    private readonly Dictionary<int, float[]> _waves = [];
    private enum Drag { None, Scrub, Move, Left, Right }
    private Drag _drag; private EditorEvent? _dragged; private double _dragAt;

    public TimeSpan Position { get; private set; }
    public Guid? Selected { get; set; }
    public int? SelectedClip { get; set; }
    public event Action<TimeSpan>? Seek;
    public event Action<Guid?, int?>? SelectionRequested;

    public TimelineView(EditHistory edit) { _edit = edit; ClipToBounds = true; Focusable = true; MinHeight = 110; }

    public void SetPosition(TimeSpan t, bool follow)
    {
        Position = t;
        if (follow && _drag == Drag.None && _scale > 0 && (X(t) > Bounds.Width - 30 || X(t) < Label)) ScrollTo(t.TotalSeconds - 1);
        InvalidateVisual();
    }
    public void SetWave(int stream, float[] peaks) { _waves[stream] = peaks; InvalidateVisual(); }
    public void SetThumbnails(IEnumerable<Thumbnail> thumbs)
    {
        _thumbs = thumbs.Select(t =>
        {
            var b = new WriteableBitmap(new PixelSize(t.Width, t.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            using var fb = b.Lock();
            for (var y = 0; y < t.Height; y++) System.Runtime.InteropServices.Marshal.Copy(t.Pixels, y * t.Width * 4, fb.Address + y * fb.RowBytes, t.Width * 4);
            return (b, t.Time.TotalSeconds);
        }).ToList();
        InvalidateVisual();
    }

    private double Length => Math.Max(0.1, _edit.Current.Duration.TotalSeconds);
    private double Fit => Math.Max(0.01, (Bounds.Width - Label - 12) / Length);
    private double Scale => Math.Max(Fit, _scale);
    private double X(TimeSpan t) => X(t.TotalSeconds);
    private double X(double s) => Label + (s - _scroll) * Scale;
    private TimeSpan T(double x) => TimeSpan.FromSeconds(Math.Clamp((x - Label) / Scale + _scroll, 0, Length));
    private void ScrollTo(double s) { _scroll = Math.Clamp(s, 0, Math.Max(0, Length - (Bounds.Width - Label - 12) / Scale)); InvalidateVisual(); }
    public void Zoom(double factor, double? aroundX = null)
    {
        var x = aroundX ?? Math.Clamp(X(Position), Label, Math.Max(Label, Bounds.Width));
        var t = (x - Label) / Scale + _scroll;
        _scale = Math.Clamp(Scale * factor, Fit, Math.Max(Fit, 400));
        ScrollTo(t - (x - Label) / Scale);
    }

    /// <summary>Puts overlapping items on separate lines.</summary>
    private static List<(EditorEvent Event, int Lane)> Lanes(IEnumerable<EditorEvent> events, out int count)
    {
        var ends = new List<TimeSpan>(); var result = new List<(EditorEvent, int)>();
        foreach (var e in events.OrderBy(e => e.Start))
        {
            var lane = ends.FindIndex(end => end <= e.Start);
            if (lane < 0) { lane = ends.Count; ends.Add(default); }
            ends[lane] = e.End; result.Add((e, lane));
        }
        count = Math.Max(1, ends.Count);
        return result;
    }

    private sealed record Item(EditorEvent Event, Rect Box);
    private (List<Item> Items, double VideoTop, double CaptionTop, double ZoomTop, double NoteTop, double Bottom) Arrange()
    {
        var p = _edit.Current;
        var items = new List<Item>();
        foreach (var m in p.Events.OfType<MarkerEvent>()) items.Add(new(m, new Rect(X(m.Start) - 6, Ruler, 13, Markers - 2)));
        var video = Ruler + Markers;
        var captionTop = video + Video + Gap + p.AudioTracks.Count * (Sound + Gap);
        var hasCaptions = p.Events.Any(e => e is CaptionEvent); // the row only takes space when it is used
        var keyTop = captionTop + (hasCaptions ? Row + Gap : 0);
        var hasKeys = p.Events.Any(e => e is KeyEvent);
        foreach (var e in p.Events.OfType<KeyEvent>()) items.Add(new(e, new Rect(X(e.Start), keyTop, Math.Max(6, e.Duration.TotalSeconds * Scale), Row - 3)));
        var cameraTop = keyTop + (hasKeys ? Row + Gap : 0);
        var hasCamera = p.Events.Any(e => e is CameraEvent);
        foreach (var e in p.Events.OfType<CameraEvent>()) items.Add(new(e, new Rect(X(e.Start), cameraTop, Math.Max(6, e.Duration.TotalSeconds * Scale), Row - 3)));
        var voiceTop = cameraTop + (hasCamera ? Row + Gap : 0);
        var zoomTop = voiceTop + (p.Events.Any(e => e is VoiceoverEvent) ? Row + Gap : 0);
        foreach (var e in p.Events.OfType<VoiceoverEvent>()) items.Add(new(e, Box(e, voiceTop, 0)));
        Rect Box(EditorEvent e, double top, int lane) => new(X(e.Start), top + lane * Row, Math.Max(6, e.Duration.TotalSeconds * Scale), Row - 3);
        foreach (var e in p.Events.OfType<CaptionEvent>()) items.Add(new(e, Box(e, captionTop, 0)));
        var zoomLanes = Lanes(p.Events.OfType<ZoomEvent>(), out var zooms);
        foreach (var (e, lane) in zoomLanes) items.Add(new(e, Box(e, zoomTop, lane)));
        var noteTop = zoomTop + (zoomLanes.Count == 0 ? 0 : zooms * Row + Gap);
        var noteLanes = Lanes(p.Events.OfType<AnnotationEvent>(), out var notes);
        foreach (var (e, lane) in noteLanes) items.Add(new(e, Box(e, noteTop, lane)));
        return (items, video, captionTop, zoomTop, noteTop, noteTop + (noteLanes.Count == 0 ? 0 : notes * Row) + 4);
    }
    protected override Size MeasureOverride(Size available) => new(double.IsInfinity(available.Width) ? 800 : available.Width, Math.Max(110, Arrange().Bottom));

    private static FormattedText Write(string s, double size, IBrush brush) => new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, size, brush);
    private static readonly Typeface Face = new("avares://Showflow.App/Fonts#Figtree", weight: FontWeight.Medium);
    // Colours from the design: green sound, purple zooms, markup in its own colour, amber chapter flags.
    private static IBrush Back => AppTheme.Window;
    private static IBrush Lane => AppTheme.Surface1;
    private static readonly IBrush Wave = new SolidColorBrush(Color.Parse("#30B356")), WaveLane = new SolidColorBrush(Color.Parse("#30B356"), 0.09),
        ZoomBrush = new SolidColorBrush(Color.Parse(AppTheme.Zoom), 0.32), ZoomEdge = new SolidColorBrush(Color.Parse(AppTheme.Zoom)),
        CutBrush = new SolidColorBrush(Color.FromArgb(205, 14, 14, 16)), TakeBrush = new SolidColorBrush(Color.Parse("#3B82F6"), 0.35), MarkerBrush = new SolidColorBrush(Color.Parse("#FFB020"));
    private static IBrush CaptionBrush => AppTheme.Surface3;

    public override void Render(DrawingContext c)
    {
        var p = _edit.Current; var width = Bounds.Width;
        var (items, video, captionTop, zoomTop, noteTop, bottom) = Arrange();
        c.FillRectangle(Back, new Rect(Bounds.Size));
        void Name(string s, double y) => c.DrawText(Write(s, 12, AppTheme.Text3), new Point(14, y));
        Name("Video", video + 14); if (p.Events.Any(e => e is MarkerEvent)) Name("Markers", Ruler + 2); if (p.Events.Any(e => e is ZoomEvent)) Name("Zoom", zoomTop + 3); if (p.Events.Any(e => e is AnnotationEvent)) Name("Markup", noteTop + 3); if (p.Events.Any(e => e is CaptionEvent)) Name("Captions", captionTop + 3); if (p.Events.Any(e => e is KeyEvent)) Name("Keys", captionTop + (p.Events.Any(e => e is CaptionEvent) ? Row + Gap : 0) + 3); if (p.Events.Any(e => e is CameraEvent)) Name("Camera", captionTop + (p.Events.Any(e => e is CaptionEvent) ? Row + Gap : 0) + (p.Events.Any(e => e is KeyEvent) ? Row + Gap : 0) + 3); if (p.Events.Any(e => e is VoiceoverEvent)) Name("New takes", zoomTop - Row - Gap + 3);
        for (var i = 0; i < p.AudioTracks.Count; i++) Name(p.AudioTracks[i].Kind == AudioKind.System ? "Computer" : "Mic", video + Video + Gap + i * (Sound + Gap) + 9);

        using var clip = c.PushClip(new Rect(Label - 7, 0, Math.Max(0, width - Label + 7), Math.Max(bottom, Bounds.Height)));
        double from = _scroll, to = _scroll + (width - Label) / Scale;
        var step = new[] { 0.1, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 1800, 3600 }.FirstOrDefault(s => s * Scale >= 64, 3600);
        for (var s = Math.Floor(from / step) * step; s <= Math.Min(to, Length); s += step)
        {
            c.DrawLine(new Pen(AppTheme.Text3, 1), new Point(X(s), Ruler - 6), new Point(X(s), Ruler));
            var t = TimeSpan.FromSeconds(s);
            c.DrawText(Write(step < 1 ? TimeText.Format(t) : t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss"), 10, AppTheme.Text3), new Point(X(s) + 3, 2));
        }
        double x0 = X(0), x1 = X(Length);
        var track = new Rect(x0, video, x1 - x0, Video);
        c.FillRectangle(Lane, track);
        if (_thumbs.Count > 0)
            using (c.PushClip(track))
            {
                var w = Video * _thumbs[0].Image.Size.Width / _thumbs[0].Image.Size.Height;
                for (var x = x0; x < Math.Min(x1, width); x += w)
                    if (x + w > Label) { var s = (x + w / 2 - Label) / Scale + _scroll; c.DrawImage(_thumbs.MinBy(t => Math.Abs(t.Time - s)).Image, new Rect(x, video, w, Video)); }
            }
        for (var i = 0; i < p.AudioTracks.Count; i++)
        {
            var a = p.AudioTracks[i]; var top = video + Video + Gap + i * (Sound + Gap);
            c.FillRectangle(WaveLane, new Rect(x0, top, x1 - x0, Sound));
            if (!_waves.TryGetValue(a.StreamIndex, out var peaks) || peaks.Length == 0) continue;
            var gain = a.Muted ? 0 : a.Volume;
            for (var x = Math.Max(x0, Label); x < Math.Min(x1, width); x += 2)
            {
                var i0 = (int)(((x - Label) / Scale + _scroll) * MediaAnalysis.PeaksPerSecond); var i1 = Math.Max(i0 + 1, (int)(((x + 2 - Label) / Scale + _scroll) * MediaAnalysis.PeaksPerSecond));
                float max = 0; for (var k = Math.Max(0, i0); k < Math.Min(i1, peaks.Length); k++) max = Math.Max(max, peaks[k]);
                var h = Math.Max(1, Math.Min(1, max * gain) * (Sound - 4));
                c.FillRectangle(Wave, new Rect(x, top + (Sound - h) / 2, 1.5, h));
            }
        }
        var clips = Timeline.ClipsOf(p);
        for (var i = 0; i < clips.Count; i++)
        {
            var k = clips[i]; var r = new Rect(X(k.Start), video, Math.Max(1, k.Length.TotalSeconds * Scale), Video);
            if (k.Removed) { c.FillRectangle(CutBrush, new Rect(r.X, video, r.Width, zoomTop - video - Gap)); if (r.Width > 34) c.DrawText(Write("Cut", 11, Ui.Dim), new Point(r.X + 6, video + 15)); }
            if (Math.Abs(k.Speed - 1) > 0.01 && r.Width > 30) c.DrawText(Write($"{k.Speed:0.##}×", 12, Brushes.White), new Point(r.X + 6, video + 4));
            c.DrawRectangle(null, new Pen(SelectedClip == i ? AppTheme.Selection : Back, 2), r.Deflate(SelectedClip == i ? 1 : 0.5), 3, 3);
        }
        foreach (var (e, b) in items)
        {
            if (b.Right < Label - 7 || b.X > width) continue;
            var outline = e.Id == Selected ? new Pen(AppTheme.Text, 1.5) : null;
            if (e is MarkerEvent)
            {
                var g = new StreamGeometry(); using (var o = g.Open()) { o.BeginFigure(new(b.X, b.Y + 2), true); o.LineTo(new(b.Right, b.Y + 2)); o.LineTo(new(b.Center.X, b.Bottom)); o.EndFigure(true); }
                c.DrawGeometry(MarkerBrush, outline, g);
                continue;
            }
            var colour = e is AnnotationEvent a && Color.TryParse(a.Color, out var col) && a.Color != "#111111" ? col : (Color?)null;
            var brush = colour is { } m ? new SolidColorBrush(m, 0.28) : e is AnnotationEvent ? CaptionBrush : e is VoiceoverEvent ? TakeBrush : e is KeyEvent or CameraEvent ? CaptionBrush : e is CaptionEvent k2 ? (Timeline.IsRemoved(p, k2.Start + k2.Duration / 2) ? Lane : CaptionBrush) : ZoomBrush;
            var edge = outline ?? (colour is { } m2 ? new Pen(new SolidColorBrush(m2, 0.8), 1) : e is ZoomEvent ? new Pen(ZoomEdge, 1) : null);
            c.DrawRectangle(brush, edge, b, 4, 4);
            var text = e is AnnotationEvent { IsRedaction: true, Text: { Length: > 0 } found } ? "Cover · " + found switch { "Email address" => "email", "Phone number" => "phone", "Card number" => "card", _ => "text" }
                : e is CameraEvent ce ? (ce.Hidden ? "Camera hidden" : "Camera large")
                : e is AnnotationEvent n ? (n.Shape switch { AnnotationShape.Rectangle => "Box", AnnotationShape.Mask => "Cover", var other => other.ToString() }) + (n.Text is { Length: > 0 } ? ": " + n.Text.ReplaceLineEndings(" ") : "") : e is ZoomEvent z ? $"{z.Scale:0.0}×{(z.Automatic ? " auto" : "")}" : e is VoiceoverEvent ? "New take" : e is KeyEvent key ? key.Keys : e is CaptionEvent said ? said.Text.ReplaceLineEndings(" ") : "";
            if (b.Width > 30) using (c.PushClip(b.Deflate(2))) c.DrawText(Write(text, 11, e is CaptionEvent ? AppTheme.Text2 : AppTheme.Text), new Point(b.X + 6, b.Y + 3));
        }
        var px = X(Position);
        c.DrawLine(new Pen(AppTheme.Text, 1.5), new Point(px, 0), new Point(px, Math.Max(bottom, Bounds.Height)));
        c.DrawEllipse(AppTheme.Text, null, new Point(px, 7), 6, 6);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs a)
    {
        base.OnPointerPressed(a);
        Focus();
        var at = a.GetPosition(this);
        if (!a.GetCurrentPoint(this).Properties.IsLeftButtonPressed || at.X < Label - 7) return;
        a.Pointer.Capture(this); a.Handled = true;
        var (items, video, _, zoomTop, _, _) = Arrange();
        var hit = at.Y >= Ruler ? items.LastOrDefault(i => i.Box.Inflate(new Thickness(3, 0)).Contains(at)) : null;
        if (hit is not null)
        {
            SelectionRequested?.Invoke(hit.Event.Id, null);
            if (hit.Event is VoiceoverEvent) return; // stays with the sentence it replaces
            _dragged = hit.Event; _dragAt = at.X;
            var edge = Math.Min(7, hit.Box.Width / 3);
            _drag = hit.Event is MarkerEvent ? Drag.Move : at.X < hit.Box.X + edge ? Drag.Left : at.X > hit.Box.Right - edge ? Drag.Right : Drag.Move;
            return;
        }
        SelectionRequested?.Invoke(null, at.Y >= video && at.Y < zoomTop ? Timeline.IndexAt(_edit.Current, T(at.X)) : null);
        _drag = Drag.Scrub;
        Seek?.Invoke(T(at.X));
    }

    protected override void OnPointerMoved(PointerEventArgs a)
    {
        base.OnPointerMoved(a);
        var at = a.GetPosition(this);
        if (_drag == Drag.Scrub) { Seek?.Invoke(T(at.X)); return; }
        if (_drag == Drag.None || _dragged is not { } e)
        {
            var over = Arrange().Items.LastOrDefault(i => i.Box.Inflate(new Thickness(3, 0)).Contains(at));
            var edge = over is not null && over.Event is not (MarkerEvent or VoiceoverEvent) && (at.X < over.Box.X + Math.Min(7, over.Box.Width / 3) || at.X > over.Box.Right - Math.Min(7, over.Box.Width / 3));
            Cursor = new Cursor(edge ? StandardCursorType.SizeWestEast : over is not null ? StandardCursorType.Hand : StandardCursorType.Arrow);
            return;
        }
        if (_drag == Drag.Move && Math.Abs(at.X - _dragAt) < 3 && ReferenceEquals(_edit.Current.Events.FirstOrDefault(x => x.Id == e.Id), e)) return; // a click, not a drag
        var d = TimeSpan.FromSeconds((at.X - _dragAt) / Scale);
        TimeSpan min = TimeSpan.FromSeconds(0.1), end = _edit.Current.Duration;
        TimeSpan Clamp(TimeSpan v, TimeSpan lo, TimeSpan hi) => v < lo ? lo : v > hi ? (hi < lo ? lo : hi) : v;
        TimeSpan Snap(TimeSpan v) => Math.Abs((v - Position).TotalSeconds) * Scale < 7 ? Position : v; // the playhead is a handy target
        var next = _drag switch
        {
            Drag.Left => Clamp(Snap(e.Start + d), TimeSpan.Zero, e.End - min) is var s ? e with { Start = s, Duration = e.End - s } : e,
            Drag.Right => e with { Duration = Clamp(Snap(e.End + d), e.Start + min, end) - e.Start },
            _ => e with { Start = Clamp(Snap(e.Start + d), TimeSpan.Zero, end - e.Duration) }
        };
        _edit.ReplaceEvent(next, "time" + e.Id);
    }
    protected override void OnPointerReleased(PointerReleasedEventArgs a) { base.OnPointerReleased(a); End(); a.Pointer.Capture(null); }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) { base.OnPointerCaptureLost(e); End(); }
    private void End() { _drag = Drag.None; _dragged = null; _edit.EndMerge(); }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs a)
    {
        base.OnPointerWheelChanged(a);
        if (a.KeyModifiers.HasFlag(KeyModifiers.Control)) Zoom(Math.Pow(1.25, a.Delta.Y), Math.Max(Label, a.GetPosition(this).X));
        else if (_scale > Fit) ScrollTo(_scroll - (a.Delta.Y + a.Delta.X) * 80 / Scale);
        else return; // let the surrounding area scroll up and down
        a.Handled = true;
    }
}
