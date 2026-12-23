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
        if (args is ["--self-test-text", var textWork]) return SelfTest.RunTextAsync(textWork).GetAwaiter().GetResult();
        if (args is ["--self-test-ai", var aiWork, var aiServer, var aiModel]) return SelfTest.RunAssistantAsync(aiWork, aiServer, aiModel).GetAwaiter().GetResult();
        if (args is ["--self-test-speech", var work, var speech]) return SelfTest.RunSpeechAsync(work, speech).GetAwaiter().GetResult();
        if (args is ["--transcribe", var model, var sound, var language, var prompt]) return Transcriber.RunHelperAsync(model, sound, language, prompt).GetAwaiter().GetResult();
        // Showflow --toggle-recording: for a desktop shortcut (Wayland). Starts or stops recording in the running Showflow.
        if (args.Contains(GlobalShortcut.ToggleArgument) && GlobalShortcut.Tell("toggle")) return 0;
        if (args.Contains("--pause-recording") && GlobalShortcut.Tell("pause")) return 0;
        if (args.Contains("--region-recording") && GlobalShortcut.Tell("region")) return 0;
        Updates.AfterUpdate(args);
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder
        .Configure<App>()
        .UsePlatformDetect()
        .WithInterFont()
        .LogToTrace();
}
