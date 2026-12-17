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
    private readonly StackPanel _rows = new() { Spacing = 6 };
    private readonly TextBlock _summary = Ui.Text("", 13, color: Ui.Dim);
    public event Action? Changed;
    /// <summary>What the main screen's button says.</summary>
    public string Summary { get; private set; } = "";
    private readonly Dictionary<string, (CancellationTokenSource Stop, TextBlock Shown)> _downloads = [];

    public SpeechPanel()
    {
        var words = new Button { Content = Ui.IconText(Icons.Text, "Word list for names and terms…") }.Quiet();
        words.Click += async (_, _) => await WordListDialog.ShowAsync(this);
        Width = 380;
        Content = Dialogs.Spaced(Ui.Text("Speech models", 17, true), _summary, _rows, words);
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
        _summary.Text = here.Count == 0 ? "Download one to turn speech into text. It runs on this computer; recordings are never uploaded."
            : $"Using {here.Sum(m => m.Megabytes)} MB. The selected model is used for transcribing.";
        Announce();
        foreach (var m in Transcriber.Models) _rows.Children.Add(Row(m, m.IsHere && m == preferred));
    }

    private void Announce()
    {
        Summary = _downloads.Count > 0 ? $"Downloading speech model, {_downloads.Values.First().Shown.Text}" : Preferred() is { IsHere: true } m ? $"Speech model: {m.Name}" : "Get a speech model";
        Changed?.Invoke();
    }

    private Control Row(SpeechModel m, bool selected)
    {
        var row = new DockPanel { MinHeight = 42 };
        Control action;
        if (_downloads.TryGetValue(m.File, out var d))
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
        else action = Ui.Button("Download", () => { _ = DownloadAsync(m); }).With(Icons.Download);
        action.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(action, Dock.Right);
        row.Children.Add(action);
        var name = new StackPanel { Children = { Ui.Text(m.Name, 14, true), Ui.Text($"{m.About}. {m.Megabytes} MB", 12, color: Ui.Dim) } };
        var pick = new RadioButton { Content = name, IsChecked = selected, IsEnabled = m.IsHere, GroupName = "speech-model", Padding = new Thickness(6, 0, 0, 0) };
        pick.IsCheckedChanged += (_, _) => { if (pick.IsChecked == true && AppSettings.Current.SpeechModel != m.File) AppSettings.Change(s => s with { SpeechModel = m.File }); Announce(); };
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
