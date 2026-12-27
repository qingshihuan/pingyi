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
    private readonly CheckBox _autoRead = new() { Name = "AutoReadTranslation" };
    private readonly ComboBox _asr = new(), _tts = new(), _speaker = new(), _speed = new();
    private readonly ComboBox _asrDevice = new() { Name = "DictationDevice" }, _ttsDevice = new() { Name = "ReadingDevice" };
    private readonly Button _detect = new() { Name = "DetectSpeechDevices", Classes = { "secondary", "small-action" } };
    private readonly SpeechDevicePicker _devices;
    private readonly SpeechPack[] _dictationPacks;
    private readonly Button _asrInstall = new(), _ttsInstall = new(), _save = new(), _cancel = new();
    private readonly Button _preview = new() { Name = "PreviewSpeechButton" };
    private ISpeechSession? _audition;
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ProgressBar _progress = new() { Maximum = 1, Height = 5, IsVisible = false };
    private CancellationTokenSource? _download;
    private bool _closed;
    private SpeechPack Asr => _dictationPacks[Math.Max(0, _asr.SelectedIndex)];
    private SpeechPack Tts => _tts.SelectedIndex == 1 ? SpeechPack.QwenTts : SpeechPack.Melo;
    private SpeechOptions Selection => new(Asr, Tts, SpeechOptions.Speakers[_speaker.SelectedIndex],
        75 + _speed.SelectedIndex * 25)
    {
        DictationEnabled = _dictation.IsChecked == true, ReadingEnabled = _reading.IsChecked == true,
        AutoReadTranslation = _autoRead.IsChecked == true,
        DictationDevice = _devices.Dictation, ReadingDevice = _devices.Reading
    };

    public SpeechOptionsWindow(ISpeechProvider service)
    {
        _service = service;
        Title = Pick("语音听写与朗读", "Dictation and read aloud");
        Classes.Add("workspace");
        Styles.Add(new WorkspaceStyles());
        Width = 588; Height = 652; MinWidth = 390; MinHeight = 370;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        var options = service.Options;
        _dictationPacks = SpeechPackText.DictationPacks(service);
        var body = new StackPanel { Spacing = 9 };
        TextBlock Caption(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Classes = { "workspace-help" } };
        void AddOption(ComboBox combo, string name, string[] labels, int selected, Button? install = null,
            CheckBox? enabled = null, CheckBox? extra = null)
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
                if (extra == null) body.Children.Add(enabled);
                else
                {
                    enabled.Margin = new Thickness(0, 0, 20, 0);
                    body.Children.Add(new WrapPanel { Children = { enabled, extra } });
                }
            }
            else body.Children.Add(new TextBlock { Text = name, FontWeight = FontWeight.SemiBold });
            body.Children.Add(row);
        }
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
        var privacy = Caption(Pick("语音在本机处理，不保存录音。听写和朗读可分别选择运行设备。",
            "Audio stays on this device. Choose a processor for each task. Recordings are never saved."));
        privacy.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(privacy);
        Grid.SetColumn(_detect, 1);
        header.Children.Add(_detect);
        body.Children.Add(header);
        _asr.Name = "DictationModel";
        _tts.Name = "ReadingModel";
        _asrInstall.Name = "InstallDictationModel";
        _ttsInstall.Name = "InstallReadingModel";
        _status.Name = "SpeechOptionsStatus";
        void DeviceRow(ComboBox combo, string title)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 12 };
            var label = Caption(title);
            label.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(label);
            combo.Classes.Add("workspace-field");
            combo.HorizontalAlignment = HorizontalAlignment.Stretch;
            Grid.SetColumn(combo, 1);
            row.Children.Add(combo);
            body.Children.Add(row);
        }
        _dictation.IsChecked = options.DictationEnabled;
        _reading.IsChecked = options.ReadingEnabled;
        string Label(SpeechPack pack) => SpeechPackText.Describe(pack, service.Inspect(pack), showInstalled: false);
        var qwenSupported = service.Inspect(SpeechPack.QwenTts).Supported;
        AddOption(_asr, Pick("启用语音听写", "Enable dictation"),
            _dictationPacks.Select(Label).ToArray(),
            Math.Max(0, Array.IndexOf(_dictationPacks, options.Dictation)), _asrInstall, _dictation);
        DeviceRow(_asrDevice, Pick("听写设备", "Dictation device"));
        _autoRead.IsChecked = options.AutoReadTranslation;
        _autoRead.Content = Pick("翻译完成后自动朗读译文", "Automatically read translations aloud");
        ToolTip.SetTip(_autoRead, Pick("原文始终手动朗读。关闭后仍可手动朗读译文。",
            "Source text is read on request. You can still read translations manually."));
        AddOption(_tts, Pick("启用原文与译文朗读", "Enable read aloud"),
            qwenSupported || options.Reading == SpeechPack.QwenTts
                ? [Label(SpeechPack.Melo), Label(SpeechPack.QwenTts)] : [Label(SpeechPack.Melo)],
            options.Reading == SpeechPack.QwenTts ? 1 : 0, _ttsInstall, _reading, _autoRead);
        DeviceRow(_ttsDevice, Pick("朗读设备", "Reading device"));
        _devices = new(service, _asrDevice, _ttsDevice, this);
        _devices.Changed += () => { if (!_closed && _download == null && _audition == null) Refresh(); };
        _detect.Click += async (_, _) => await _devices.DetectAsync();
        if (!qwenSupported) body.Children.Add(Caption(Pick("Qwen3-TTS 暂不可用，需要支持 AVX2 的 CPU 和配套朗读组件。",
            "Qwen3-TTS is unavailable. It needs an AVX2 CPU and a compatible voice engine.")));
        AddOption(_speaker, Pick("Qwen3-TTS 音色", "Qwen3-TTS voice"),
            [Pick("按朗读语言自动选择", "Match text language"), .. SpeechOptions.Speakers.Skip(1)],
            Array.IndexOf(SpeechOptions.Speakers, options.Speaker));
        AddOption(_speed, Pick("朗读语速", "Reading speed"), ["0.75×", "1.0×", "1.25×", "1.5×"], (options.Speed - 75) / 25);
        body.Children.Add(Caption(Pick("自动模式可回退到 CPU。手动指定的显卡不可用时，请重新选择。",
            "Auto can fall back to CPU. Choose another device if a pinned GPU is unavailable.")));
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
        Opened += (_, _) =>
        {
            if (Screens.ScreenFromWindow(this) is not { } display) return;
            var max = Math.Max(MinHeight, Math.Floor(display.WorkingArea.Height / display.Scaling) - 52);
            if (Height <= max) return;
            Height = max;
            Position = new PixelPoint(Position.X, display.WorkingArea.Y + (int)(8 * display.Scaling));
        };
        _asr.SelectionChanged += (_, _) => { if (_download == null) Refresh(); };
        _tts.SelectionChanged += (_, _) => { if (_download == null) Refresh(); };
        _dictation.IsCheckedChanged += (_, _) => Refresh();
        _reading.IsCheckedChanged += (_, _) => Refresh();
        _asrInstall.Click += async (_, _) => await Download(Asr);
        _ttsInstall.Click += async (_, _) => await Download(Tts);
        _preview.Click += async (_, _) => await PreviewAsync();
        _save.Click += (_, _) =>
        {
            if (_closed || !_save.IsEnabled) return;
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
        _devices.SetModels(Asr, Tts);
        _detect.Content = _devices.Detecting ? Pick("检测中…", "Detecting…") : Pick("重新检测", "Detect again");
        _detect.IsEnabled = idle && !_devices.Detecting;
        var dictation = _service.Inspect(Asr);
        var voice = _service.Inspect(Tts);
        _preview.IsEnabled = _download == null && _reading.IsChecked == true && voice.Installed && voice.Supported;
        _preview.Content = _audition == null ? Pick("试听", "Preview") : Pick("停止", "Stop");
        _dictation.IsEnabled = _reading.IsEnabled = _save.IsEnabled = idle;
        _asr.IsEnabled = idle && _dictation.IsChecked == true;
        _autoRead.IsEnabled = _tts.IsEnabled = _speed.IsEnabled = idle && _reading.IsChecked == true;
        _asrDevice.IsEnabled = _asr.IsEnabled;
        _ttsDevice.IsEnabled = _tts.IsEnabled;
        var missingAsr = _asr.IsEnabled && dictation.Supported && _devices.Missing(true);
        var missingTts = _tts.IsEnabled && voice.Supported && _devices.Missing(false);
        var unavailable = (_asr.IsEnabled && !dictation.Supported) || (_tts.IsEnabled && !voice.Supported);
        var saved = _service.Options;
        var cannotEnable = (_asr.IsEnabled && !dictation.Supported && (!saved.DictationEnabled || saved.Dictation != Asr))
            || (_tts.IsEnabled && !voice.Supported && (!saved.ReadingEnabled || saved.Reading != Tts));
        if (missingAsr || missingTts || cannotEnable) _save.IsEnabled = false;
        if (missingTts) _preview.IsEnabled = false;
        _speaker.IsEnabled = _tts.IsEnabled && voice.Supported && Tts == SpeechPack.QwenTts;
        _cancel.Content = _download == null ? Pick("取消", "Cancel") : Pick("停止下载", "Cancel download");
        _progress.IsVisible = _download != null;
        foreach (var (button, info) in new[] { (_asrInstall, dictation), (_ttsInstall, voice) })
        {
            button.Content = !info.Supported ? Pick("不可用", "Unavailable")
                : info.Installed ? Pick("已安装", "Installed")
                : info.RemainingBytes == 0 ? Pick("安装", "Install")
                : Pick("下载", "Download");
            button.IsEnabled = info.Supported && !info.Installed && (button == _asrInstall ? _asr.IsEnabled : _tts.IsEnabled);
            ToolTip.SetTip(button, button.IsEnabled && info.RemainingBytes > 0
                ? Pick("还需下载 ", "Remaining download ") + SpeechPackText.Size(info.RemainingBytes) : null);
        }
        var asrHint = !_asr.IsEnabled ? "" : Asr switch
        {
            SpeechPack.QwenAsr => Pick("听写与本地翻译共用 llama.cpp。", "Dictation shares llama.cpp with local translation. "),
            SpeechPack.QwenAsrOnnx => Pick("沿用旧版 ONNX 听写模型。", "Using the legacy ONNX model. "),
            _ => ""
        };
        _status.Text = missingAsr || missingTts ? DeviceError
            : _asr.IsEnabled && !dictation.Supported && Asr == SpeechPack.QwenAsr ? SpeechPackText.LlamaUnavailable
            : unavailable ? Pick("所选语音模型不可用，请改选其他模型。", "Speech model unavailable. Choose another one.")
            : asrHint + (_tts.IsEnabled && voice.VoiceRuntimePending
                ? SpeechPackText.RuntimeHint(voice)
                : Pick("优先从魔搭下载，超时或过慢时切换到 Hugging Face。",
                    "Models use ModelScope first, then Hugging Face on timeout or sustained slow speeds."));
    }

    internal static string DeviceError => Pick("所选显卡不可用。请在语音设置中重新检测，或改用「自动选择」「仅 CPU」。",
        "The selected speech GPU is unavailable. Detect again in Voice settings or choose Auto or CPU.");

    private async Task PreviewAsync()
    {
        if (_audition != null) { _audition.Dispose(); return; }
        if (_closed || !_preview.IsEnabled) return;
        if (_service.Busy)
        { _status.Text = Pick("请先结束其他听写、朗读或下载。", "Finish other speech tasks or downloads first."); return; }
        using var session = _audition = _service.Preview(Selection, UiText.IsEnglish);
        Refresh();
        _status.Text = Pick("正在试听所选语音…", "Previewing voice…");
        string? error = null;
        try
        {
            await session.RunAsync(new Progress<SpeechProgress>(p =>
            {
                if (_audition == session && !_closed && p.Device.Length > 0)
                    _status.Text = Pick("正在试听 · ", "Previewing · ") + p.Device;
            }), CancellationToken.None);
        }
        catch (OperationCanceledException) { }
        catch (SpeechDeviceUnavailableException) { error = DeviceError; }
        catch { error = Pick("试听失败，请检查音频设备和语音包。", "Check your audio device and model."); }
        finally
        {
            _audition = null;
            if (!_closed)
            {
                Refresh();
                if (error != null) _status.Text = error;
            }
        }
    }

    private async Task Download(SpeechPack pack)
    {
        if (_download != null || _closed || _audition != null) return;
        var info = _service.Inspect(pack);
        if (info.Installed || !info.Supported) return;
        using var stop = _download = new CancellationTokenSource();
        var installing = true;
        _progress.Value = 0;
        Refresh();
        var update = new Progress<double>(value =>
        {
            if (_download != stop || _closed || !installing) return;
            _progress.Value = value;
            _status.Text = SpeechPackText.DownloadStatus(_service, pack, value);
        });
        _status.Text = info.RemainingBytes == 0 ? Pick("正在校验安装文件…", "Verifying local files…")
            : Pick("正在连接下载源…", "Connecting…");
        string status;
        try
        {
            await _service.InstallAsync(pack, update, stop.Token);
            stop.Token.ThrowIfCancellationRequested();
            if (!_service.Installed(pack)) throw new InvalidDataException();
            status = Pick("安装完成。点击保存后使用所选语音包。", "Installed. Save to apply your selection.");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        { status = Pick("下载已停止，下次可继续。", "Download cancelled. You can resume later."); }
        catch
        { status = Pick("无法安装。请检查网络、空间或其他下载，稍后重试。", "Install failed. Check your network, disk space or other downloads, then retry."); }
        finally
        {
            installing = false;
            if (!_closed)
            {
                var combo = pack == Asr ? _asr : _tts;
                var index = combo.SelectedIndex;
                var labels = combo.Items.Cast<string>().ToArray();
                labels[index] = SpeechPackText.Describe(pack, _service.Inspect(pack), showInstalled: false);
                combo.ItemsSource = labels;
                combo.SelectedIndex = index;
            }
            if (!_closed && info.VoiceRuntimePending && !_service.Inspect(pack).VoiceRuntimePending)
            {
                _status.Text = Pick("正在检测朗读设备…", "Detecting voice devices…");
                await _devices.RefreshAfterInstallAsync();
            }
            _download = null;
        }
        if (!_closed)
        {
            Refresh();
            if (_save.IsEnabled) _status.Text = status;
        }
    }
}
