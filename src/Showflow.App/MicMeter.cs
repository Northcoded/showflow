using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Showflow.Media.Capture;

namespace Showflow.App;

/// <summary>
/// The microphone meter on Home, as designed: 12 bars, green up to −12 dB, amber to −3 dB, red above, with the peak
/// bar held for a second. <see cref="Advice"/> says when it's too quiet or too loud, and nothing when it's fine.
/// </summary>
internal sealed class MicMeter : StackPanel
{
    private static readonly double[] Heights = [5, 7, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18];
    // The level, in dB, at which each bar lights.
    private static readonly double[] From = [-60, -52, -45, -38, -31, -24, -18, -12, -8, -3, -1.5, -0.5];
    private static readonly IBrush Green = new SolidColorBrush(Color.Parse("#30B356")), Amber = new SolidColorBrush(Color.Parse("#F5A623")),
        Red = new SolidColorBrush(Color.Parse("#E5342A")), Unlit = new SolidColorBrush(Color.Parse("#3A3A40"));
    private int _peak = -1; private DateTime _peakAt;
    private readonly Queue<(DateTime At, double Db)> _recent = new();

    public MicMeter()
    {
        Orientation = Orientation.Horizontal; Spacing = 2; Height = 18; VerticalAlignment = VerticalAlignment.Center;
        foreach (var h in Heights) Children.Add(new Rectangle { Width = 3, Height = h, RadiusX = 1, RadiusY = 1, Fill = Unlit, VerticalAlignment = VerticalAlignment.Bottom });
        Avalonia.Automation.AutomationProperties.SetName(this, "Microphone level");
    }

    public static double Decibels(double level) => level <= 0 ? -90 : level * 60 - 60;

    private static IBrush ColourOf(int i) => i < 8 ? Green : i < 10 ? Amber : Red;

    /// <summary>Shows a level (0–1 from <see cref="MicLevel"/>); null when the microphone is off.</summary>
    public void Show(double? level)
    {
        var now = DateTime.UtcNow;
        if (level is not { } l)
        {
            foreach (var c in Children.OfType<Rectangle>()) { c.Height = 2; c.Fill = Unlit; }
            _recent.Clear(); _peak = -1;
            return;
        }
        var db = Decibels(l);
        _recent.Enqueue((now, db));
        while (_recent.Count > 0 && now - _recent.Peek().At > TimeSpan.FromSeconds(5)) _recent.Dequeue();
        var lit = From.Count(f => db >= f);
        if (lit - 1 >= _peak || now - _peakAt > TimeSpan.FromSeconds(1)) { _peak = lit - 1; _peakAt = now; }
        for (var i = 0; i < Children.Count; i++)
        {
            var bar = (Rectangle)Children[i];
            bar.Height = Heights[i];
            bar.Fill = i < lit || i == _peak ? ColourOf(i) : Unlit;
        }
    }

    /// <summary>
    /// Too loud when it reached the red in the last two seconds; too quiet when there was sound (above −50 dB, so not
    /// just the room) but it never got above −40 dB for three seconds. Null when it's fine.
    /// </summary>
    public string? Advice
    {
        get
        {
            var now = DateTime.UtcNow;
            if (_recent.Any(r => now - r.At < TimeSpan.FromSeconds(2) && r.Db >= -1.5)) return "Too loud. It may sound distorted. Lower the input level.";
            var last3 = _recent.Where(r => now - r.At < TimeSpan.FromSeconds(3)).ToList();
            if (_recent.Count > 0 && now - _recent.Peek().At >= TimeSpan.FromSeconds(3) && last3.Count > 0 && last3.Any(r => r.Db > -50) && last3.All(r => r.Db < -40))
                return "Very quiet. Move closer or raise the input level.";
            return null;
        }
    }
}
