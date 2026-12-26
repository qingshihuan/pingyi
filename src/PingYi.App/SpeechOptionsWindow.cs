using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PingYi.Core;
using static PingYi.App.CaptureUiText;

namespace PingYi.App;

internal sealed class SpeechOptionsWindow : Window
{
    private readonly ISpeechProvider _service;
    private readonly CheckBox _dictation = new() { Name = "DictationEnabled" }, _reading = new() { Name = "ReadingEnabled" };
    private readonly ComboBox _asr = new(), _tts = new(), _speaker = new(), _speed = new();
    private readonly Button _asrInstall = new(), _ttsInstall = new(), _save = new(), _cancel = new();
    private readonly Button _preview = new() { Name = "PreviewSpeechButton" };
    private ISpeechSession? _audition;
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ProgressBar _progress = new() { Maximum = 1, Height = 5, IsVisible = false };
    private CancellationTokenSource? _download;
    private bool _closed;
    private SpeechPack Asr => _asr.SelectedIndex == 1 ? SpeechPack.QwenAsr : SpeechPack.XAsr;
    private SpeechPack Tts => _tts.SelectedIndex == 1 ? SpeechPack.QwenTts : SpeechPack.Melo;
    private SpeechOptions Selection => new(Asr, Tts, SpeechOptions.Speakers[_speaker.SelectedIndex],
        75 + _speed.SelectedIndex * 25)
    { DictationEnabled = _dictation.IsChecked == true, ReadingEnabled = _reading.IsChecked == true };

    public SpeechOptionsWindow(ISpeechProvider service)
    {
        _service = service;
        Title = Pick("语音听写与朗读", "Dictation and read aloud");
        Classes.Add("workspace");
        Styles.Add(new WorkspaceStyles());
        Width = 540; Height = 580; MinWidth = 380; MinHeight = 370;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        var options = service.Options;
        var body = new StackPanel { Spacing = 12 };
        TextBlock Caption(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Classes = { "workspace-help" } };
        void AddOption(ComboBox combo, string name, string[] labels, int selected, Button? install = null,
            CheckBox? enabled = null)
        {
            combo.ItemsSource = labels;
            combo.SelectedIndex = selected;
            combo.HorizontalAlignment = HorizontalAlignment.Stretch;
            combo.Classes.Add("workspace-field");
            AutomationProperties.SetName(combo, name);
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
            row.Children.Add(combo);
            if (install != null)
            {
                install.Classes.Add("secondary");
                Grid.SetColumn(install, 1);
                row.Children.Add(install);
            }
            if (enabled != null)
            {
                enabled.Content = name;
                enabled.FontWeight = FontWeight.SemiBold;
                body.Children.Add(enabled);
            }
            else body.Children.Add(new TextBlock { Text = name, FontWeight = FontWeight.SemiBold });
            body.Children.Add(row);
        }
        body.Children.Add(Caption(Pick("语音包按需下载，识别和朗读在本机完成。不会保存录音或自动发送听写内容。",
            "Download only the voices you use. Audio stays on this device. Dictation is never sent automatically.")));
        _dictation.IsChecked = options.DictationEnabled;
        _reading.IsChecked = options.ReadingEnabled;
        string Label(SpeechPack pack) => SpeechPackText.Describe(pack, service.Inspect(pack), showInstalled: false);
        var qwenSupported = service.Inspect(SpeechPack.QwenTts).Supported;
        AddOption(_asr, Pick("启用语音听写", "Enable dictation"),
            [Label(SpeechPack.XAsr), Label(SpeechPack.QwenAsr)],
            options.Dictation == SpeechPack.QwenAsr ? 1 : 0, _asrInstall, _dictation);
        AddOption(_tts, Pick("启用译文朗读", "Enable read aloud"),
            qwenSupported ? [Label(SpeechPack.Melo), Label(SpeechPack.QwenTts)] : [Label(SpeechPack.Melo)],
            qwenSupported && options.Reading == SpeechPack.QwenTts ? 1 : 0, _ttsInstall, _reading);
        if (!qwenSupported) body.Children.Add(Caption(Pick("本机不支持 AVX2，无法使用 Qwen3-TTS。",
            "Qwen3-TTS requires AVX2, unavailable on this device.")));
        AddOption(_speaker, Pick("Qwen3-TTS 音色", "Qwen3-TTS voice"),
            [Pick("按译文语言自动选择", "Match output language"), "Vivian", "Serena", "Uncle_Fu",
             "Dylan", "Eric", "Ryan", "Aiden", "Ono_Anna", "Sohee"],
            Array.IndexOf(SpeechOptions.Speakers, options.Speaker));
        AddOption(_speed, Pick("朗读语速", "Reading speed"), ["0.75×", "1.0×", "1.25×", "1.5×"], (options.Speed - 75) / 25);
        _save.Name = "SaveSpeechOptions";
        _save.Content = Pick("保存", "Save");
        _cancel.Content = Pick("取消", "Cancel");
        _save.Classes.Add("primary"); _cancel.Classes.Add("secondary"); _preview.Classes.Add("secondary");
        _status.Classes.Add("workspace-help");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        var footer = new StackPanel { Spacing = 8, Children = { _progress, _status,
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right,
                Children = { _preview, _cancel, _save } } } };
        var layout = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), Margin = new Thickness(20), RowSpacing = 10 };
        layout.Children.Add(new ScrollViewer { Content = body });
        Grid.SetRow(footer, 1);
        layout.Children.Add(footer);
        Content = layout;
        _asr.SelectionChanged += (_, _) => Refresh();
        _tts.SelectionChanged += (_, _) => Refresh();
        _dictation.IsCheckedChanged += (_, _) => Refresh();
        _reading.IsCheckedChanged += (_, _) => Refresh();
        _asrInstall.Click += async (_, _) => await Download(Asr);
        _ttsInstall.Click += async (_, _) => await Download(Tts);
        _preview.Click += async (_, _) => await PreviewAsync();
        _save.Click += (_, _) =>
        {
            try
            {
                _service.Save(Selection);
                Close();
            }
            catch { _status.Text = Pick("语音设置保存失败，请检查文件权限。", "Unable to save speech preferences."); }
        };
        _cancel.Click += (_, _) => { if (_download != null) _download.Cancel(); else Close(); };
        Closed += (_, _) => { _closed = true; _download?.Cancel(); _audition?.Dispose(); };
        Refresh();
    }

    private void Refresh()
    {
        var idle = _download == null && _audition == null;
        _preview.IsEnabled = _download == null && _reading.IsChecked == true && _service.Installed(Tts);
        _preview.Content = _audition == null ? Pick("试听", "Preview") : Pick("停止", "Stop");
        _dictation.IsEnabled = _reading.IsEnabled = _save.IsEnabled = idle;
        _asr.IsEnabled = idle && _dictation.IsChecked == true;
        _tts.IsEnabled = _speed.IsEnabled = idle && _reading.IsChecked == true;
        _speaker.IsEnabled = _tts.IsEnabled && Tts == SpeechPack.QwenTts;
        _cancel.Content = _download == null ? Pick("取消", "Cancel") : Pick("停止下载", "Cancel download");
        _progress.IsVisible = _download != null;
        foreach (var (button, pack) in new[] { (_asrInstall, Asr), (_ttsInstall, Tts) })
        {
            var installed = _service.Installed(pack);
            button.Content = installed ? Pick("已安装", "Installed") : Pick("下载", "Download");
            button.IsEnabled = !installed && (button == _asrInstall ? _asr.IsEnabled : _tts.IsEnabled);
        }
        _status.Text = Pick("优先从魔搭下载，超时或持续低速时自动切换到 Hugging Face。", "Downloads use ModelScope first and switch to Hugging Face on timeout or sustained slow speeds.")
            + (Tts == SpeechPack.QwenTts ? Pick("Qwen3-TTS 需要 AVX2。", " Qwen3-TTS requires AVX2.")
                : Pick("MeloTTS 支持中文和英语。", " MeloTTS supports Chinese and English."));
    }

    private async Task PreviewAsync()
    {
        if (_audition != null) { _audition.Dispose(); return; }
        if (_service.Busy)
        { _status.Text = Pick("请先结束其他听写、朗读或下载。", "Finish other speech tasks or downloads first."); return; }
        using var session = _audition = _service.Preview(Selection, UiText.IsEnglish);
        Refresh();
        _status.Text = Pick("正在试听所选语音…", "Previewing voice…");
        bool failed = false;
        try { await session.RunAsync(new Progress<SpeechProgress>(), CancellationToken.None); }
        catch (OperationCanceledException) { }
        catch { failed = true; }
        finally
        {
            _audition = null;
            if (!_closed)
            {
                Refresh();
                if (failed) _status.Text = Pick("试听失败，请检查音频设备和语音包。", "Check your audio device and model.");
            }
        }
    }

    private async Task Download(SpeechPack pack)
    {
        if (_download != null) return;
        using var stop = _download = new CancellationTokenSource();
        _progress.Value = 0;
        Refresh();
        var update = new Progress<double>(value =>
        {
            if (_download != stop || _closed) return;
            _progress.Value = value;
            _status.Text = value >= .95 ? Pick("正在校验并安装…", "Verifying and installing…")
                : Pick($"正在下载 {value / .95:P0}", $"Downloading {value / .95:P0}") + " · " + SpeechPackText.Source(_service);
        });
        _status.Text = Pick("正在连接下载源…", "Connecting…");
        string status;
        try
        {
            await _service.InstallAsync(pack, update, stop.Token);
            status = Pick("安装完成。点击保存后使用所选语音包。", "Installed. Save to apply your selection.");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        { status = Pick("下载已停止，下次可继续。", "Download cancelled. You can resume later."); }
        catch
        { status = Pick("无法安装。请检查网络、空间或其他下载，稍后重试。", "Install failed. Check your network, disk space or other downloads, then retry."); }
        finally { _download = null; }
        if (!_closed) { Refresh(); _status.Text = status; }
    }
}
