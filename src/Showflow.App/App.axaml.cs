using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.Styling;
using Avalonia.Media;

namespace Showflow.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    /// <summary>
    /// Semi's palette, retinted to Showflow's neutral greys and orange. Its brushes are shared objects that every
    /// control refers to, so changing their colour here changes it everywhere.
    /// </summary>
    private void Retint()
    {
        void Set(string key, string color)
        {
            if (TryGetResource(key, ThemeVariant.Dark, out var r) && r is SolidColorBrush b) b.Color = Color.Parse(color);
        }
        Set("SemiColorPrimary", "#FF8A1F"); Set("SemiColorPrimaryPointerover", "#FFA04A"); Set("SemiColorPrimaryActive", "#E5760F"); Set("SemiColorPrimaryDisabled", "#6B4A2A");
        foreach (var k in new[] { "SemiColorPrimaryLight", "SemiColorPrimaryLightPointerover", "SemiColorPrimaryLightActive", "SemiColorFocusBorder", "SemiColorLink" }) Set(k, "#FF8A1F");
        Set("SemiColorBackground0", "#1B1B1D"); Set("SemiColorBackground1", "#2A2A2C"); Set("SemiColorBackground2", "#313134");
        Set("SemiColorBackground3", "#363639"); Set("SemiColorBackground4", "#434347"); Set("SemiColorText0", "#F3F2EF");
        Resources["SemiFontFamilyRegular"] = new FontFamily("avares://Showflow.App/Fonts#Figtree");
    }

    public override void OnFrameworkInitializationCompleted()
    {
        RequestedThemeVariant = ThemeVariant.Dark;
        Retint();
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
