using Avalonia;
using Showflow.Media;

namespace Showflow.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // Showflow --self-test FOLDER [--audio]: records, edits and exports without opening a window.
        if (args is ["--self-test", var folder, ..]) return SelfTest.RunAsync(folder, args.Contains("--audio")).GetAwaiter().GetResult();
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder
        .Configure<App>()
        .UsePlatformDetect()
        .WithInterFont()
        .LogToTrace();
}
