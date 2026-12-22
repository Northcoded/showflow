using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.VisualTree;
using Showflow.Media.Capture;

namespace Showflow.App;

/// <summary>
/// Covers one screen with a dimmed layer to draw the box to record. Drag to draw it; drag inside to move it; drag its
/// corners or edges to resize. The size is shown in the screen's real pixels, and a button makes it exactly
/// 1920 × 1080, which fills a 1080p video pixel for pixel (zooms start sharp). Enter records, Esc cancels.
/// </summary>
internal sealed class AreaPicker : Window
{
    private readonly TaskCompletionSource<AreaRect?> _done = new();
    private readonly PixelSize _pixels;
    private Rect _box;
    private Point _from; private Rect _start; private string? _grip;
    private readonly TextBlock _size = new() { FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White };
    private readonly StackPanel _tools;
    private readonly Button _shape;
    private (int A, int B) _ratio = (0, 0); // 0: free

    private void ShowShape() => _shape.Content = new StackPanel
    {
        Orientation = Orientation.Horizontal, Spacing = 6,
        Children = { new TextBlock { Text = _ratio.A == 0 ? "Free" : $"{_ratio.A}:{_ratio.B}", VerticalAlignment = VerticalAlignment.Center }, Ui.Icon(Icons.Down, 14) },
    };
    private readonly Canvas _layer = new();
    private readonly Control _shade;
    private const double Grip = 10;

    private AreaPicker(Screen? screen, AreaRect? last)
    {
        SystemDecorations = SystemDecorations.None;
        Topmost = true; ShowInTaskbar = false; CanResize = false;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Cursor = new Cursor(StandardCursorType.Cross);
        _pixels = screen?.Bounds.Size ?? new PixelSize(1920, 1080);
        if (screen is not null)
        {
            Position = screen.Bounds.Position;
            Width = screen.Bounds.Width / screen.Scaling; Height = screen.Bounds.Height / screen.Scaling;
        }
        WindowState = WindowState.FullScreen;

        var hint = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(224, 30, 30, 34)), BorderBrush = new SolidColorBrush(Color.FromArgb(36, 255, 255, 255)), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 9),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 28, 0, 0), IsHitTestVisible = false,
            Child = new TextBlock
            {
                Foreground = Brushes.White, FontSize = 14, TextAlignment = TextAlignment.Center,
                Text = "Drag to draw · drag edges or corners to adjust · Enter start · Esc cancel" +
                       (CaptureSources.IsWayland ? "\nYour desktop will ask which screen next: choose this one." : ""),
            },
        };
        // The toolbar, as designed: the size in real pixels, the shape, whole screen, then Cancel and Start recording.
        var chip = new SolidColorBrush(Color.Parse("#1E1E22")); var line = new SolidColorBrush(Color.Parse("#34343A"));
        _size.Padding = new Thickness(0); _size.FontFeatures = Ui.Digits; _size.FontSize = 14;
        var sizeBox = new Border { Height = 40, Padding = new Thickness(12, 0), CornerRadius = new CornerRadius(10), Background = chip, BorderBrush = line, BorderThickness = new Thickness(1), Child = _size };
        _size.VerticalAlignment = VerticalAlignment.Center;
        Button Plain(string text, Action act, double height = 40)
        {
            var b = new Button { Content = text, Height = height, Padding = new Thickness(12, 0), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(0), Background = Brushes.Transparent, Foreground = new SolidColorBrush(Color.Parse("#D0D0D6")), FontSize = 14, FontWeight = FontWeight.SemiBold, VerticalContentAlignment = VerticalAlignment.Center };
            b.Click += (_, _) => act();
            return b;
        }
        _shape = new Button { Height = 40, Padding = new Thickness(12, 0, 10, 0), CornerRadius = new CornerRadius(10), Background = chip, BorderBrush = line, BorderThickness = new Thickness(1), Foreground = Brushes.White, FontSize = 14, FontWeight = FontWeight.SemiBold, VerticalContentAlignment = VerticalAlignment.Center };
        ShowShape();
        MenuItem Shape(string text, Action pick) { var m = new MenuItem { Header = text }; m.Click += (_, _) => { pick(); ShowShape(); }; return m; }
        var shapes = new MenuFlyout { Placement = Avalonia.Controls.PlacementMode.Top };
        foreach (var (label, a, b) in new[] { ("Free", 0, 0), ("16:9", 16, 9), ("4:3", 4, 3), ("1:1", 1, 1), ("9:16", 9, 16) })
            shapes.Items.Add(Shape(label, () => { _ratio = (a, b); if (a > 0) Ratio(a, b); }));
        shapes.Items.Add(new Separator());
        shapes.Items.Add(Shape("Exactly 1920 × 1080 (sharpest in a 1080p video)", () => { _ratio = (16, 9); Fit(1920, 1080); }));
        if (last is { IsWhole: false } before) shapes.Items.Add(Shape("Same as last time", () => Set(new Rect(before.X * Bounds.Width, before.Y * Bounds.Height, before.Width * Bounds.Width, before.Height * Bounds.Height))));
        _shape.Flyout = shapes;
        var whole = Plain("Whole screen", () => Set(new Rect(0, 0, Bounds.Width, Bounds.Height)));
        var cancel = Plain("Cancel", () => Finish(null), 44); cancel.FontSize = 15;
        ToolTip.SetTip(cancel, "Esc");
        var start = new Button
        {
            Height = 44, Padding = new Thickness(14, 0, 18, 0), CornerRadius = new CornerRadius(11), BorderThickness = new Thickness(0), Background = new SolidColorBrush(Color.Parse("#E5342A")), Foreground = Brushes.White,
            FontSize = 15, FontWeight = FontWeight.Bold, VerticalContentAlignment = VerticalAlignment.Center,
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9, Children = { new Avalonia.Controls.Shapes.Ellipse { Width = 12, Height = 12, Fill = Brushes.White, VerticalAlignment = VerticalAlignment.Center }, new TextBlock { Text = "Start recording", VerticalAlignment = VerticalAlignment.Center } } },
        };
        ToolTip.SetTip(start, "Enter");
        start.Click += (_, _) => Accept();
        _tools = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { sizeBox, _shape, whole, new Border { Width = 1, Height = 28, Background = new SolidColorBrush(Color.Parse("#3A3A40")), Margin = new Thickness(2, 0) }, cancel, start },
        };
        var toolbar = new Border
        {
            Height = 60, Padding = new Thickness(10, 0, 8, 0), CornerRadius = new CornerRadius(14), Background = new SolidColorBrush(Color.FromArgb(224, 30, 30, 34)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(36, 255, 255, 255)), BorderThickness = new Thickness(1), BoxShadow = BoxShadows.Parse("0 16 40 0 #80000000"), Child = _tools, IsVisible = false,
        };
        _tools.VerticalAlignment = VerticalAlignment.Center;
        _layer.Children.Add(toolbar);
        _shade = new Shade(this);
        Content = new Panel { Children = { _shade, _layer, hint } };
        // Before dragging the whole screen dims and only the hint shows.
        Opened += (_, _) => { Activate(); Focus(); };
        Closed += (_, _) => _done.TrySetResult(null);
    }

    /// <summary>Asks for a box on the screen of <paramref name="source"/>. Null when cancelled.</summary>
    public static Task<AreaRect?> PickAsync(Window owner, CaptureSource source, AreaRect? last)
    {
        var screens = owner.Screens;
        var screen = source.Width > 0
            ? screens.All.FirstOrDefault(s => s.Bounds.X == source.X && s.Bounds.Y == source.Y) ?? screens.All.FirstOrDefault(s => s.Bounds.Contains(new PixelPoint(source.X + 1, source.Y + 1)))
            : screens.ScreenFromWindow(owner);
        var picker = new AreaPicker(screen ?? screens.Primary, last);
        picker.Show();
        return picker._done.Task;
    }

    private double PixelsPerUnit => _pixels.Width / Math.Max(1, Bounds.Width);

    private void Set(Rect r)
    {
        double w = Bounds.Width, h = Bounds.Height;
        var minimum = 64 / PixelsPerUnit;
        r = new Rect(Math.Clamp(r.X, 0, w - minimum), Math.Clamp(r.Y, 0, h - minimum), Math.Max(minimum, r.Width), Math.Max(minimum, r.Height));
        _box = new Rect(r.X, r.Y, Math.Min(r.Width, w - r.X), Math.Min(r.Height, h - r.Y));
        var (_, _, pw, ph) = Area().In(_pixels.Width, _pixels.Height);
        _size.Text = $"{pw} × {ph}";
        // The toolbar sits under the box, or inside its bottom when there's no room below.
        var bar = (Control)_layer.Children[0];
        bar.IsVisible = true;
        bar.Measure(Size.Infinity);
        var x = Math.Clamp(_box.Right - bar.DesiredSize.Width, 8, Math.Max(8, w - bar.DesiredSize.Width - 8));
        var y = _box.Bottom + 10 + bar.DesiredSize.Height < h ? _box.Bottom + 10 : Math.Max(8, _box.Bottom - bar.DesiredSize.Height - 10);
        Canvas.SetLeft(bar, x); Canvas.SetTop(bar, y);
        _shade.InvalidateVisual();
    }

    /// <summary>Exactly this many real pixels, centred on the current box, or as close as the screen allows.</summary>
    private void Fit(int pw, int ph)
    {
        double w = Math.Min(pw / PixelsPerUnit, Bounds.Width), h = Math.Min(ph / PixelsPerUnit, Bounds.Height);
        Set(new Rect(Math.Clamp(_box.Center.X - w / 2, 0, Bounds.Width - w), Math.Clamp(_box.Center.Y - h / 2, 0, Bounds.Height - h), w, h));
    }

    private void Ratio(int a, int b)
    {
        var h = _box.Width * b / a;
        if (h > Bounds.Height) { h = Bounds.Height; Set(new Rect(_box.X, 0, h * a / b, h)); }
        else Set(new Rect(_box.X, Math.Max(0, Math.Min(Bounds.Height - h, _box.Center.Y - h / 2)), _box.Width, h));
    }

    private AreaRect Area() => new(_box.X / Bounds.Width, _box.Y / Bounds.Height, _box.Width / Bounds.Width, _box.Height / Bounds.Height);

    private void Accept() { if (_box.Width > 0) Finish(Area()); } // Enter with nothing drawn does nothing

    private void Finish(AreaRect? a) { _done.TrySetResult(a); Close(); }

    /// <summary>The dimmed screen with the box cut out of it, drawn under the toolbar.</summary>
    private sealed class Shade(AreaPicker picker) : Control
    {
        public override void Render(DrawingContext c) => picker.Draw(c, Bounds.Size);
    }

    private void Draw(DrawingContext c, Size size)
    {
        var dim = new SolidColorBrush(Color.FromArgb(140, 0, 0, 0));
        double w = size.Width, h = size.Height;
        if (_box.Width <= 0) { c.FillRectangle(dim, new Rect(size)); return; }
        c.FillRectangle(dim, new Rect(0, 0, w, _box.Top));
        c.FillRectangle(dim, new Rect(0, _box.Bottom, w, h - _box.Bottom));
        c.FillRectangle(dim, new Rect(0, _box.Top, _box.Left, _box.Height));
        c.FillRectangle(dim, new Rect(_box.Right, _box.Top, w - _box.Right, _box.Height));
        c.FillRectangle(new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)), _box); // so the inside can be dragged
        c.DrawRectangle(new Pen(new SolidColorBrush(Color.Parse("#EF4444")), 2), _box);
        foreach (var p in Corners()) c.DrawRectangle(Brushes.White, new Pen(new SolidColorBrush(Color.Parse("#EF4444")), 2), new Rect(p.X - 5, p.Y - 5, 10, 10));
    }

    private Point[] Corners() => [_box.TopLeft, _box.TopRight, _box.BottomLeft, _box.BottomRight];

    /// <summary>Which part of the box a point is on: a corner or edge to resize ("nw", "e", …), inside to move, or none.</summary>
    private string? GripAt(Point p)
    {
        bool l = Math.Abs(p.X - _box.Left) <= Grip, r = Math.Abs(p.X - _box.Right) <= Grip, t = Math.Abs(p.Y - _box.Top) <= Grip, b = Math.Abs(p.Y - _box.Bottom) <= Grip;
        bool inX = p.X >= _box.Left - Grip && p.X <= _box.Right + Grip, inY = p.Y >= _box.Top - Grip && p.Y <= _box.Bottom + Grip;
        var v = t && inX ? "n" : b && inX ? "s" : "";
        var hz = l && inY ? "w" : r && inY ? "e" : "";
        if (v + hz != "") return v + hz;
        return _box.Contains(p) ? "move" : null;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.Source is Visual v && v.FindAncestorOfType<Button>(true) is not null) return;
        _from = e.GetPosition(this); _start = _box;
        _grip = GripAt(_from) ?? "new";
        e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this);
        if (_grip is null)
        {
            Cursor = new Cursor(GripAt(p) switch
            {
                "move" => StandardCursorType.SizeAll, "n" or "s" => StandardCursorType.SizeNorthSouth, "e" or "w" => StandardCursorType.SizeWestEast,
                "nw" or "se" => StandardCursorType.TopLeftCorner, "ne" or "sw" => StandardCursorType.TopRightCorner, _ => StandardCursorType.Cross,
            });
            return;
        }
        var d = p - _from;
        double l = _start.Left, t = _start.Top, r = _start.Right, b = _start.Bottom;
        switch (_grip)
        {
            case "new":
                if (_ratio.A > 0) // keep the chosen shape while drawing
                {
                    var dw = Math.Abs(p.X - _from.X); var dh = dw * _ratio.B / _ratio.A;
                    p = new Point(_from.X + Math.Sign(p.X - _from.X + 0.001) * dw, _from.Y + Math.Sign(p.Y - _from.Y + 0.001) * dh);
                }
                Set(new Rect(new Point(Math.Min(_from.X, p.X), Math.Min(_from.Y, p.Y)), new Point(Math.Max(_from.X, p.X), Math.Max(_from.Y, p.Y)))); return;
            case "move": Set(new Rect(Math.Clamp(l + d.X, 0, Bounds.Width - _start.Width), Math.Clamp(t + d.Y, 0, Bounds.Height - _start.Height), _start.Width, _start.Height)); return;
        }
        if (_grip.Contains('w')) l = Math.Min(l + d.X, r - 20);
        if (_grip.Contains('e')) r = Math.Max(r + d.X, l + 20);
        if (_grip.Contains('n')) t = Math.Min(t + d.Y, b - 20);
        if (_grip.Contains('s')) b = Math.Max(b + d.Y, t + 20);
        Set(new Rect(new Point(l, t), new Point(r, b)));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_grip == "new" && (_box.Width < 8 || _box.Height < 8)) { if (_start.Width > 0) Set(_start); else { _box = default; ((Control)_layer.Children[0]).IsVisible = false; _shade.InvalidateVisual(); } } // a click, not a drag
        _grip = null;
        e.Pointer.Capture(null);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape) { Finish(null); e.Handled = true; }
        else if (e.Key is Key.Enter or Key.Return) { Accept(); e.Handled = true; }
    }
}
