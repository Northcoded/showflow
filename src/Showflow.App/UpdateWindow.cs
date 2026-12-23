using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Threading;
using Showflow.Storage;

namespace Showflow.App;

/// <summary>
/// "Update to poc-43": what's new, then Update now (download, check, put in place) and Restart Showflow. Recordings,
/// projects and settings aren't touched; only Showflow's own file is replaced.
/// </summary>
internal static class UpdateWindow
{
    private static Window? _open;

    public static async Task ShowAsync(MainWindow main, Updates.Release r)
    {
        if (_open is { } already) { already.Activate(); return; }
        var target = Updates.Target;
        var w = new Window { Title = "Update Showflow", SizeToContent = SizeToContent.WidthAndHeight, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        _open = w;
        var notes = new TextBlock { Text = Plain(r.Notes), FontSize = 13, Foreground = Ui.Dim, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var notesBox = new Border { CornerRadius = new CornerRadius(10), Background = AppTheme.Surface1, Padding = new Thickness(14, 12), MaxHeight = 240,
            Child = new ScrollViewer { Content = notes }, IsVisible = !string.IsNullOrWhiteSpace(r.Notes) };
        var bar = new ProgressBar { Minimum = 0, Maximum = 1, Height = 8, IsVisible = false };
        var state = Ui.Text(target is null
            ? "Showflow can’t replace itself here (it wasn’t started from the downloaded file, or can’t write to its folder), so this opens the download page."
            : "Your recordings, projects and settings stay as they are. Only Showflow itself is replaced.", 12, color: Ui.Faint);
        var later = new Button { Content = "Later", IsCancel = true };
        var skip = new Button { Content = "Skip this version", Background = Avalonia.Media.Brushes.Transparent, BorderThickness = new Thickness(0) };
        var go = new Button { Content = target is null ? "Open download page" : "Update now", IsDefault = true }.Primary();
        using var stop = new CancellationTokenSource();
        later.Click += (_, _) => w.Close();
        skip.Click += (_, _) => { AppSettings.Change(x => x with { SkippedUpdate = r.Tag }); w.Close(); };
        w.Closing += (_, _) => stop.Cancel();
        var installed = false;
        go.Click += async (_, _) =>
        {
            if (target is null) { Updates.OpenInBrowser(r.Url); w.Close(); return; }
            if (installed)
            {
                if (main.Recorder.IsBusy) { state.Text = "Finish the recording first, then restart."; return; }
                if (Showflow.Media.Exporter.Busy) { state.Text = "An export is still running. Restart once it’s done."; return; }
                Updates.Restart(target);
                (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();
                return;
            }
            go.IsEnabled = skip.IsEnabled = false; bar.IsVisible = true;
            var mb = r.Size / 1048576.0;
            var progress = new Progress<double>(v => { bar.Value = v; state.Text = mb > 0 ? $"Downloading {v * mb:0} of {mb:0} MB…" : $"Downloading… {v * 100:0}%"; });
            try
            {
                var file = await Updates.DownloadAsync(r, target, progress, stop.Token);
                state.Text = "Checking the download…";
                Updates.Install(file, target);
                installed = true;
                bar.IsVisible = false;
                state.Text = $"{r.Tag} is ready. Restart Showflow to use it, or carry on: it’ll be used next time you open Showflow.";
                go.Content = "Restart Showflow"; go.IsEnabled = true;
                later.Content = "Restart later";
            }
            catch (OperationCanceledException) { }
            catch (Exception e) when (e is HttpRequestException or IOException or UnauthorizedAccessException)
            {
                bar.IsVisible = false; go.IsEnabled = skip.IsEnabled = true;
                state.Text = e is HttpRequestException ? "Couldn’t download the update. Check you’re online and try again." : e.Message;
            }
        };
        var footer = new DockPanel { Children = { Dialogs.Right(later, go), skip } };
        DockPanel.SetDock(footer.Children[0], Dock.Right);
        w.Content = new Border
        {
            Padding = new Thickness(24), Width = 480,
            Child = Dialogs.Spaced(Ui.Text($"Update to {r.Tag}", 19, true), Ui.Text($"You have {Updates.Version}.", 13, color: Ui.Dim), notesBox, bar, state, footer),
        };
        try { await w.ShowDialog(main); }
        finally { _open = null; }
    }

    /// <summary>Once a day at most, a quiet look for a newer version; a toast offers it.</summary>
    public static async Task CheckQuietlyAsync(MainWindow main)
    {
        var s = AppSettings.Current;
        if (!s.CheckForUpdates || Updates.Number(Updates.Version) == 0) return;
        if (s.LastUpdateCheck is { } last && DateTime.UtcNow - last < TimeSpan.FromHours(20)) return;
        await Task.Delay(TimeSpan.FromSeconds(8));
        try
        {
            var r = await Updates.NewerAsync();
            AppSettings.Change(x => x with { LastUpdateCheck = DateTime.UtcNow });
            if (r is null || r.Tag == AppSettings.Current.SkippedUpdate) return;
            Dispatcher.UIThread.Post(() => main.Toast($"Showflow {r.Tag} is out.", "Update…", async () => await ShowAsync(main, r)));
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException) { } // offline: try next time
    }

    /// <summary>Release notes without Markdown's marks.</summary>
    internal static string Plain(string markdown) => string.Join('\n', markdown.ReplaceLineEndings("\n").Split('\n')
        .Select(l => l.TrimStart('#', ' ').Replace("**", "").Replace("`", "")).Select(l => l.StartsWith("- ") || l.StartsWith("* ") ? "• " + l[2..] : l)).Trim();
}
