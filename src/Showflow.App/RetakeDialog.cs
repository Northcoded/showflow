using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Showflow.Core;
using Showflow.Media;
using Showflow.Media.Capture;
using Showflow.Media.Playback;
using Showflow.Storage;

namespace Showflow.App;

/// <summary>Says one sentence again: record, listen, and use it or try once more.</summary>
internal sealed class RetakeDialog : Window
{
    private readonly string _file;
    private readonly ComboBox _mic = new() { MinWidth = 380 };
    private readonly TextBox _text;
    private readonly Button _record, _listen, _use;
    private readonly ProgressBar _level = new() { Minimum = 0, Maximum = 1, Height = 10, Width = 380 };
    private readonly TextBlock _status = Ui.Text("Press Record, wait for “Speak now”, and say the sentence.", 13, color: Ui.Dim);
    private readonly DispatcherTimer _meter;
    private readonly CancellationTokenSource _closed = new();
    private VoiceRecorder? _recorder;
    private TimeSpan? _length;
    private bool _busy;

    /// <summary>Returns the length of the take and the words, or null if the user changed their mind.</summary>
    public static async Task<(TimeSpan Length, string Text)?> ShowAsync(Window owner, string file, string words, TimeSpan room)
    {
        var d = new RetakeDialog(file, words, room);
        var used = await d.ShowDialog<bool>(owner);
        if (!used) try { File.Delete(file); } catch (IOException) { }
        return used ? (d._length!.Value, d._text.Text ?? "") : null;
    }

    private RetakeDialog(string file, string words, TimeSpan room)
    {
        _file = file;
        Title = "Re-record a sentence"; SizeToContent = SizeToContent.WidthAndHeight; CanResize = false; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _text = new TextBox { Text = words, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontSize = 17, Width = 380, MinHeight = 90 };
        _record = Ui.Button("Record", ToggleAsync).Primary(); _record.MinWidth = 90;
        _listen = Ui.Button("Listen", async () => { _status.Text = "Playing…"; await SoundPlayer.PlayAsync(_file, _closed.Token); _status.Text = Summary(room); });
        _use = Ui.Button("Use this take", () => Close(true));
        _listen.IsEnabled = _use.IsEnabled = false;
        var cancel = new Button { Content = "Cancel", IsCancel = true }; cancel.Click += (_, _) => Close(false);
        Content = new Border { Padding = new Thickness(24), Child = Dialogs.Spaced(Ui.Text("Re-record a sentence", 18, true),
            Ui.Labeled("What to say. Change it here if you say something different.", _text), Ui.Labeled("Microphone", _mic), _level, _status, Dialogs.Right(cancel, _listen, _use, _record)) };
        _status.Width = 380; _status.MinHeight = 36; // the window keeps its size whatever is said here
        _meter = new DispatcherTimer(TimeSpan.FromMilliseconds(60), DispatcherPriority.Normal, (_, _) => _level.Value = _recorder is { } r ? Math.Sqrt(r.Level) : 0);
        Opened += async (_, _) =>
        {
            try
            {
                var found = (await CaptureSources.ListAudioAsync()).Where(a => !a.IsSystemAudio).ToList();
                _mic.ItemsSource = found;
                _mic.SelectedItem = found.FirstOrDefault(a => a.Id == AppSettings.Current.Microphone) ?? found.FirstOrDefault(a => a.IsDefault) ?? found.FirstOrDefault();
                if (found.Count == 0) { _status.Text = "No microphone was found."; _record.IsEnabled = false; }
            }
            catch (Exception e) { _status.Text = "Microphones could not be listed: " + e.Message; _record.IsEnabled = false; }
        };
        Closing += (_, e) => { if (_busy) e.Cancel = true; };
        Closed += (_, _) => { _closed.Cancel(); _meter.Stop(); _recorder?.Dispose(); };
        _room = room;
    }
    private readonly TimeSpan _room;
    private string Summary(TimeSpan room) => _length is not { } l ? "" : l > room + TimeSpan.FromSeconds(0.05)
        ? $"{l.TotalSeconds:0.0} s. The original has room for {room.TotalSeconds:0.0} s, so the picture will run at {Math.Max(0.25, room / l):P0} speed here to fit."
        : $"{l.TotalSeconds:0.0} s. It fits in the original {room.TotalSeconds:0.0} s.";

    private async Task ToggleAsync()
    {
        _busy = true;
        try
        {
            if (_recorder is null)
            {
                if (_mic.SelectedItem is not AudioDevice mic) throw new InvalidOperationException("Choose a microphone first.");
                _listen.IsEnabled = _use.IsEnabled = _mic.IsEnabled = false; _length = null;
                _use.Classes.Remove("primary"); if (!_record.Classes.Contains("primary")) _record.Primary();
                _status.Text = "Opening the microphone…";
                try { _recorder = await VoiceRecorder.StartAsync(mic, _file); }
                catch { _mic.IsEnabled = true; _status.Text = "That microphone could not be used."; throw; }
                AppSettings.Change(s => s with { Microphone = mic.Id });
                _record.Content = "Stop"; _status.Text = "Speak now"; _status.Foreground = Ui.Ink; _status.FontWeight = FontWeight.Bold;
                _meter.Start();
                return;
            }
            var r = _recorder; _recorder = null; _meter.Stop(); _level.Value = 0;
            _record.Content = "Record again"; _mic.IsEnabled = true; _status.Foreground = Ui.Dim; _status.FontWeight = FontWeight.Normal; _status.Text = "Trimming…";
            try { _length = await r.StopAsync(); }
            catch { _status.Text = "That take cannot be used."; throw; }
            _listen.IsEnabled = _use.IsEnabled = true;
            _status.Text = Summary(_room);
            _record.Classes.Remove("primary"); _use.Primary(); // the next step is now to use it
        }
        finally { _busy = false; }
    }
}
