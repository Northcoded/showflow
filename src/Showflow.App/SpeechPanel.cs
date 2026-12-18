using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Showflow.Media;
using Showflow.Storage;

namespace Showflow.App;

/// <summary>Speech models on the main screen: see, download, choose and delete them. Downloads carry on while you edit.</summary>
internal sealed class SpeechPanel : UserControl
{
    private readonly StackPanel _rows = new() { Spacing = 2 };
    private readonly TextBlock _summary = Ui.Text("", 13, color: Ui.Dim);
    public event Action? Changed;
    /// <summary>What the main screen's button says.</summary>
    public string Summary { get; private set; } = "";
    private readonly Dictionary<string, (CancellationTokenSource Stop, TextBlock Shown)> _downloads = [];

    private readonly TextBlock _heading = Ui.Text("Speech models", 17, true);
    /// <summary>In Settings the page already has a heading.</summary>
    public bool Embedded { set => _heading.IsVisible = !value; }

    public SpeechPanel()
    {
        var words = new Button { Content = Ui.IconText(Icons.Text, "Word list for names and terms…") }.Quiet();
        words.Click += async (_, _) => await WordListDialog.ShowAsync(this);
        Width = 380;
        Content = Dialogs.Spaced(_heading, _summary, _rows, words);
        Transcriber.CleanUp();
        Refresh();
        AttachedToVisualTree += (_, _) => Refresh(); // the editor may have downloaded one meanwhile
    }

    /// <summary>The model used unless another is picked: the chosen one, else the best one that is here.</summary>
    public static SpeechModel Preferred() => Transcriber.Models.FirstOrDefault(m => m.File == AppSettings.Current.SpeechModel && m.IsHere) ??
        Transcriber.Models.LastOrDefault(m => m.IsHere) ?? Transcriber.Models[1];

    private void Refresh()
    {
        _rows.Children.Clear();
        var here = Transcriber.Models.Where(m => m.IsHere).ToList(); var preferred = Preferred();
        _summary.Text = here.Count == 0 ? "Click one to download it. Speech is turned into text on this computer; recordings are never uploaded."
            : $"Click a model to use it. Dimmed ones download first. {here.Sum(m => m.Megabytes)} MB used.";
        Announce();
        foreach (var m in Transcriber.Models) _rows.Children.Add(Row(m, m.IsHere && m == preferred));
    }

    private void Announce()
    {
        Summary = _downloads.Count > 0 ? $"Downloading speech model, {_downloads.Values.First().Shown.Text}" : Preferred() is { IsHere: true } m ? $"Speech model: {m.Name}" : "Get a speech model";
        Changed?.Invoke();
    }

    /// <summary>
    /// Click a model to use it. One that is not on this computer yet is shown dimmed, and clicking it downloads it
    /// and then uses it.
    /// </summary>
    private Control Row(SpeechModel m, bool selected)
    {
        var downloading = _downloads.TryGetValue(m.File, out var d);
        var mark = selected ? Ui.Icon(Icons.Check, 18, Ui.Accent) : m.IsHere || downloading ? new Border { Width = 18 } : Ui.Icon(Icons.Download, 18, Ui.Dim);
        mark.VerticalAlignment = VerticalAlignment.Center;
        var detail = downloading ? "Downloading…" : m.IsHere ? $"{m.About}. {m.Megabytes} MB" : $"{m.About}. Click to download, {m.Megabytes} MB";
        var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Children = { Ui.Text(m.Name, 14, true), Ui.Text(detail, 12, color: Ui.Dim) } };
        var inside = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(mark, Dock.Left); mark.Margin = new Thickness(0, 0, 12, 0);
        inside.Children.Add(mark); inside.Children.Add(text);
        var pick = new Button { Classes = { "card" }, HorizontalAlignment = HorizontalAlignment.Stretch, Content = new Border { Padding = new Thickness(10, 7), Child = inside }, Opacity = m.IsHere || downloading ? 1 : 0.55, Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand) };
        pick.Classes.Set("on", selected);
        ToolTip.SetTip(pick, m.IsHere ? (selected ? "In use" : "Use this model") : downloading ? "Downloading" : $"Download and use this model ({m.Megabytes} MB)");
        pick.Click += (_, _) =>
        {
            if (downloading) return;
            if (!m.IsHere) { _ = DownloadAsync(m); return; }
            AppSettings.Change(s => s with { SpeechModel = m.File });
            Refresh();
        };

        Control? action = null;
        if (downloading)
        {
            if (d.Shown.Parent is Panel old) old.Children.Remove(d.Shown); // the same text block moves along when the list is rebuilt
            action = Ui.Row(d.Shown, Ui.Button("Cancel", d.Stop.Cancel));
        }
        else if (m.IsHere)
            action = Ui.IconButton(Icons.Trash, "Delete this model", async () =>
            {
                if (!await Dialogs.Confirm(this, "Delete this model?", $"“{m.Name}” frees {m.Megabytes} MB. You can download it again at any time.", "Delete")) return;
                Transcriber.Delete(m); Refresh();
            });
        var row = new DockPanel();
        if (action is not null) { action.VerticalAlignment = VerticalAlignment.Center; action.Margin = new Thickness(6, 0, 0, 0); DockPanel.SetDock(action, Dock.Right); row.Children.Add(action); }
        row.Children.Add(pick);
        return row;
    }

    private async Task DownloadAsync(SpeechModel m)
    {
        if (_downloads.ContainsKey(m.File)) return;
        using var stop = new CancellationTokenSource();
        var shown = Ui.Text("0%", 12);
        _downloads[m.File] = (stop, shown);
        Refresh();
        var progress = new Progress<double>(v => { var text = $"{(int)(v * 100)}%"; if (shown.Text != text) { shown.Text = text; Announce(); } });
        string? problem = null;
        try { await Task.Run(() => Transcriber.DownloadAsync(m, progress, stop.Token)); }
        catch (OperationCanceledException) { }
        catch (Exception e) { problem = e.Message; }
        _downloads.Remove(m.File);
        if (problem is null && m.IsHere) AppSettings.Change(s => s with { SpeechModel = m.File }); // downloaded to be used
        Refresh();
        if (problem is not null) await Dialogs.Message(this, "The model was not downloaded", problem);
    }
}

internal static class WordListDialog
{
    public static async Task ShowAsync(Visual at)
    {
        var box = new TextBox { Text = AppSettings.Current.Words, AcceptsReturn = true, Height = 220, Width = 400, Watermark = "Zoho Deluge\nZoho CRM\nsoho = Zoho" };
        var w = new Window { Title = "Word list", SizeToContent = SizeToContent.WidthAndHeight, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var save = new Button { Content = "Save" }.Primary(); var cancel = new Button { Content = "Cancel", IsCancel = true };
        save.Click += (_, _) => { AppSettings.Change(s => s with { Words = box.Text ?? "" }); w.Close(); };
        cancel.Click += (_, _) => w.Close();
        w.Content = new Border { Padding = new Thickness(24), Child = Ui.Column(Ui.Text("Word list", 18, true),
            new Border { MaxWidth = 400, Child = Ui.Text("One name or term per line, for product and client names. To fix something that is always misheard, write what is heard, an equals sign, and what it should be. Used the next time you transcribe.", 13, color: Ui.Dim) },
            box, Dialogs.Right(cancel, save)) };
        w.Opened += (_, _) => { w.Activate(); box.Focus(); box.CaretIndex = box.Text?.Length ?? 0; };
        await w.ShowDialog(TopLevel.GetTopLevel(at) as Window ?? MainWindow.Instance!);
    }
}
