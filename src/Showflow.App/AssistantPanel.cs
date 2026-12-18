using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Showflow.Media;
using Showflow.Storage;

namespace Showflow.App;

/// <summary>
/// The optional AI helper on the main screen: point it at an Ollama server of yours and pick a model. Off until
/// you do. Only transcript text is ever sent to it.
/// </summary>
internal sealed class AssistantPanel : UserControl
{
    private readonly TextBox _address = new() { Watermark = "localhost or 192.168.1.20" };
    private readonly TextBlock _status = Ui.Text("", 12, color: Ui.Dim);
    private readonly StackPanel _rows = new() { Spacing = 2 };
    private readonly Button _off;
    private List<string> _models = [];
    private bool _checking;
    public event Action? Changed;
    private readonly TextBlock _heading = Ui.Text("AI helper", 17, true);
    /// <summary>In Settings the page already has a heading.</summary>
    public bool Embedded { set => _heading.IsVisible = !value; }

    public AssistantPanel()
    {
        Width = 380;
        _address.Text = AppSettings.Current.AssistantServer ?? "localhost";
        _status.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        var connect = Ui.Button("Connect", ConnectAsync); connect.Primary();
        _address.KeyDown += async (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) { e.Handled = true; await Ui.Guard(connect, ConnectAsync); } };
        var line = new DockPanel(); DockPanel.SetDock(connect, Dock.Right); connect.Margin = new Thickness(8, 0, 0, 0); line.Children.Add(connect); line.Children.Add(_address);
        _off = new Button { Content = Ui.IconText(Icons.Close, "Turn the AI helper off") }.Quiet();
        _off.Click += (_, _) => { AppSettings.Change(s => s with { AssistantModel = null }); _models = []; Show(); };
        var about = Ui.Text("Optional. Names your videos, adds chapters and writes summaries using Ollama on your own computer or server. Only the transcript's words are sent to it, never the video or sound.", 13, color: Ui.Dim);
        about.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        Content = Dialogs.Spaced(_heading, about, Ui.Labeled("Ollama server", line), _status, _rows, _off);
        Show();
        AttachedToVisualTree += async (_, _) => { if (Ready && _models.Count == 0 && !_checking) await QuietCheckAsync(); };
    }

    public static bool Ready => AppSettings.Current is { AssistantServer: { Length: > 0 }, AssistantModel: { Length: > 0 } };
    public static Ollama? Server => Ready ? new Ollama(AppSettings.Current.AssistantServer!) : null;
    public static string Summary => Ready ? $"AI: {Short(AppSettings.Current.AssistantModel!)}" : "AI helper";
    private static string Short(string model) => model.EndsWith(":latest") ? model[..^7] : model;

    private async Task ConnectAsync()
    {
        string address;
        try { address = Ollama.Address(_address.Text ?? ""); }
        catch (MediaException e) { _status.Text = e.Message; return; }
        _checking = true; _status.Text = $"Connecting to {new Uri(address).Authority}…"; _rows.Children.Clear();
        try
        {
            _models = await new Ollama(address).ModelsAsync();
            AppSettings.Change(s => s with { AssistantServer = address, AssistantModel = _models.Contains(s.AssistantModel ?? "") ? s.AssistantModel : null });
            if (_models.Count == 0) { _status.Text = "Connected, but there are no models on it yet. On that computer, run: ollama pull qwen3:8b"; return; }
            if (AppSettings.Current.AssistantModel is null && _models.Count == 1) AppSettings.Change(s => s with { AssistantModel = _models[0] });
            Show();
        }
        catch (MediaException e) { _status.Text = e.Message; }
        finally { _checking = false; Changed?.Invoke(); }
    }

    /// <summary>When the panel opens, refreshes the list without making a fuss if the server is asleep.</summary>
    private async Task QuietCheckAsync()
    {
        _checking = true;
        try { _models = await Server!.ModelsAsync(); Show(); }
        catch (MediaException) { _status.Text = $"{new Uri(AppSettings.Current.AssistantServer!).Authority} isn't answering right now. It will be tried again when you use the AI helper."; }
        finally { _checking = false; }
    }

    private void Show()
    {
        var s = AppSettings.Current;
        _off.IsVisible = Ready;
        _rows.Children.Clear();
        if (_models.Count == 0)
        {
            if (Ready) _status.Text = $"Using {Short(s.AssistantModel!)} on {new Uri(s.AssistantServer!).Authority}.";
            else if (!_checking) _status.Text = "Type where Ollama runs and press Connect. If it's on this computer, localhost is right.";
            Changed?.Invoke();
            return;
        }
        _status.Text = Ready ? $"Click a model to use it. Bigger ones write better and take longer." : "Connected. Click the model to use.";
        foreach (var m in _models) _rows.Children.Add(Row(m, m == s.AssistantModel));
        Changed?.Invoke();
    }

    private Control Row(string model, bool selected)
    {
        var mark = selected ? Ui.Icon(Icons.Check, 18, Ui.Accent) : new Border { Width = 18 };
        mark.VerticalAlignment = VerticalAlignment.Center; mark.Margin = new Thickness(0, 0, 12, 0);
        var inside = new DockPanel(); DockPanel.SetDock(mark, Dock.Left);
        inside.Children.Add(mark); inside.Children.Add(Ui.Text(Short(model), 14, true));
        var pick = new Button { Classes = { "card" }, HorizontalAlignment = HorizontalAlignment.Stretch, Content = new Border { Padding = new Thickness(10, 8), Child = inside }, Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand) };
        pick.Classes.Set("on", selected);
        pick.Click += (_, _) => { AppSettings.Change(s => s with { AssistantModel = model }); Show(); };
        return pick;
    }
}
