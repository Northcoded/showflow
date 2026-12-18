using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace Showflow.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        AppTheme.Install(this);
        AppTheme.Apply(AppTheme.Parse(Storage.AppSettings.Current.Theme));
        Motion.Apply();
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow();
            // An error in the interface is reported, not fatal: there may be a recording running or edits to save.
            var showing = false;
            Dispatcher.UIThread.UnhandledException += async (_, e) =>
            {
                e.Handled = true;
                Console.Error.WriteLine(e.Exception);
                if (showing) return;
                showing = true;
                try { await Dialogs.Message(desktop.MainWindow, "Something went wrong", "Your work is still open and saved as usual. If this keeps happening, please report:\n\n" + e.Exception.Message); }
                finally { showing = false; }
            };
        }
        base.OnFrameworkInitializationCompleted();
    }
}
