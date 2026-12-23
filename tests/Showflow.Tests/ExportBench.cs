using System.Diagnostics;
using Showflow.Core;
using Showflow.Media;
using Xunit;
using Xunit.Abstractions;

namespace Showflow.Tests;

/// <summary>Times an export of a real minute of screen recording. Runs only with SHOWFLOW_BENCH set to the recording.</summary>
public class ExportBench(ITestOutputHelper output)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExportMinute(bool styled)
    {
        if (Environment.GetEnvironmentVariable("SHOWFLOW_BENCH") is not { Length: > 0 } source) return;
        var duration = TimeSpan.FromSeconds(double.Parse(Environment.GetEnvironmentVariable("SHOWFLOW_BENCH_SECONDS") ?? "59"));
        var p = new RecordingProject { Width = 1920, Height = 1080, FrameRate = 30, Duration = duration };
        if (styled) p = p with { Frame = p.Frame with { Backdrop = Backdrop.Wallpaper, Wallpaper = 2 } };
        if (Environment.GetEnvironmentVariable("BENCH_ZOOM") == "1") p = p with { Events = [new ZoomEvent { Start = TimeSpan.Zero, Duration = duration, Scale = 2, CenterX = 0.4, CenterY = 0.4 }] };
        var dest = Path.Combine(Path.GetTempPath(), $"bench-{styled}.mp4");
        var clock = Stopwatch.StartNew();
        await Exporter.ExportAsync(p, source, null, dest);
        output.WriteLine($"styled={styled}: {clock.Elapsed.TotalSeconds:0.0} s for {duration.TotalSeconds:0} s of video, {new FileInfo(dest).Length / 1048576.0:0.0} MB");
        Console.WriteLine($"BENCH styled={styled}: {clock.Elapsed.TotalSeconds:0.0} s for {duration.TotalSeconds:0} s, {new FileInfo(dest).Length / 1048576.0:0.0} MB");
    }
}

public class ComposeBench
{
    [Fact]
    public void ComposeStyled()
    {
        if (Environment.GetEnvironmentVariable("SHOWFLOW_BENCH") is not { Length: > 0 }) return;
        var p = new RecordingProject { Width = 1920, Height = 1080, FrameRate = 30, Duration = TimeSpan.FromSeconds(60) };
        p = p with { Frame = p.Frame with { Backdrop = Backdrop.Wallpaper, Wallpaper = 2 } };
        if (Environment.GetEnvironmentVariable("BENCH_SQUARE") == "1") p = p with { Frame = p.Frame with { Corners = 0 } };
        if (Environment.GetEnvironmentVariable("BENCH_ZOOM") == "1") p = p with { Events = [new ZoomEvent { Start = TimeSpan.Zero, Duration = TimeSpan.FromSeconds(60), Scale = 2, CenterX = 0.4, CenterY = 0.4 }] };
        var c = new Compositor(p, null, null);
        using var src = new SkiaSharp.SKBitmap(new SkiaSharp.SKImageInfo(1920, 1080, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Opaque));
        src.Erase(new SkiaSharp.SKColor(40, 40, 44));
        using var surface = SkiaSharp.SKSurface.Create(new SkiaSharp.SKImageInfo(1920, 1080, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Opaque));
        for (var i = 0; i < 5; i++) c.Draw(surface.Canvas, src, 1920, 1080, TimeSpan.FromSeconds(i / 30.0));
        var clock = Stopwatch.StartNew();
        for (var i = 0; i < 60; i++) { src.NotifyPixelsChanged(); c.Draw(surface.Canvas, src, 1920, 1080, TimeSpan.FromSeconds(i / 30.0)); surface.Canvas.Flush(); }
        Console.WriteLine($"BENCH compose styled: {clock.Elapsed.TotalMilliseconds / 60:0.0} ms a frame");
    }
}
