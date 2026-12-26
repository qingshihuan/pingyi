using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PingYi.Core;
using static PingYi.App.CaptureUiText;

namespace PingYi.App;

public partial class ResultWindow
{
    internal ISpeechProvider? Speech { get; set; }
    internal event Func<string, Task>? InputRequested;
    internal event Action? SpeechStarting;
    private bool _inputOnly, _dirty, _settingOriginal, _dictating, _paused;
    private TranslationResult? _spokenResult;
    private ISpeechSession? _session;
    private SpeechPhase _phase;
    internal bool HasPendingInput => _session != null || (_dirty && !string.IsNullOrWhiteSpace(SourceTextBox.Text));

    private void InitializeSpeech()
    {
        SourceTextBox.PropertyChanged += (_, e) =>
        {
            if (e.Property != TextBox.TextProperty || _settingOriginal || Purpose != CapturePurpose.TranslateText) return;
            if (ProcessingProgress.IsVisible) CancelRequested?.Invoke();
            StopSpeech();
            _dirty = true;
            _incomplete = false;
            _spokenResult = null;
            TranslationTextBox.Text = "";
            RepairButton.IsVisible = false;
            PrivacyText.Text = InputPrivacy;
            SetAnalysisCancelled(Pick("原文已修改 · 按 Ctrl+Enter 翻译", "Text edited · Ctrl+Enter to translate"));
        };
        AddHandler(KeyDownEvent, async (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                if (_session != null) StopSpeech(); else Dismiss();
            }
            else if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.Control && SourceTextBox.IsFocused)
            { e.Handled = true; await SubmitAsync(); }
        }, RoutingStrategies.Tunnel);
        PropertyChanged += (_, e) =>
        {
            if ((e.Property == IsVisibleProperty && !IsVisible) ||
                (e.Property == WindowStateProperty && WindowState == WindowState.Minimized)) StopSpeech();
        };
        Closed += (_, _) => StopSpeech();
        RefreshSpeech();
    }

    private static string InputPrivacy => Pick("听写和朗读在本机完成。点击翻译后，使用当前模型处理原文。",
        "Speech runs locally. Translate sends the text to the selected model.");

    internal void ShowInput()
    {
        _inputOnly = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        BeginPurpose(CapturePurpose.TranslateText);
        PrivacyText.Text = InputPrivacy;
        SetAnalysisCancelled(Pick("输入、粘贴或听写原文", "Type, paste or dictate text"));
        ShowCurrent();
        SourceTextBox.Focus();
    }

    private void SetOriginal(string value)
    {
        _settingOriginal = true;
        SourceTextBox.IsUndoEnabled = false;
        try { SourceTextBox.Text = value; SourceTextBox.CaretIndex = value.Length; }
        finally { SourceTextBox.IsUndoEnabled = true; _settingOriginal = false; }
    }

    private void ClearDraft()
    {
        ResetSpeech();
        SetOriginal("");
        TranslationTextBox.Text = "";
        ClearQrResults();
        StatusText.Text = "";
    }

    private void ResetSpeech()
    {
        StopSpeech();
        _spokenResult = null;
        _dirty = false;
    }

    internal void BeginInputTranslation()
    {
        StopSpeech();
        _incomplete = false;
        _spokenResult = null;
        TranslationTextBox.Text = "";
        RepairButton.IsVisible = false;
        PrivacyText.Text = InputPrivacy;
        UpdateLoadingStatus(Pick("正在翻译原文…", "Translating text…"));
    }

    private void RefreshSpeech()
    {
        var text = Purpose == CapturePurpose.TranslateText;
        var busy = ProcessingProgress.IsVisible;
        var playing = _session != null && !_dictating;
        SourceTextBox.IsReadOnly = _dictating;
        SourceTextBox.PlaceholderText = Pick("在此输入或粘贴，也可以点击听写", "Type, paste or select Dictate");
        ImageActionPanel.IsVisible = RetryButton.IsVisible = !_inputOnly;
        ImageActionPanel.IsEnabled = RetryButton.IsEnabled = !_dictating && !_dirty;
        RetryButton.IsEnabled &= !busy;
        DictateButton.IsEnabled = !busy && (!_dictating || _phase == SpeechPhase.Listening);
        DictateLabel.Text = _dictating ? Pick("结束", "Finish") : Pick("听写", "Dictate");
        VoiceSettingsButton.Content = _dictating ? Pick("取消", "Cancel") : Pick("语音设置", "Voice");
        ReadAloudButton.IsVisible = text;
        TranslateInputButton.IsVisible = text && (_inputOnly || !RepairButton.IsVisible || !string.IsNullOrWhiteSpace(SourceTextBox.Text));
        CopyAllButton.IsVisible = !text || !RepairButton.IsVisible;
        ReadAloudButton.IsEnabled = _spokenResult != null && !busy && !_dictating && (!playing || _phase == SpeechPhase.Speaking);
        ReadAloudLabel.Text = playing ? _paused ? Pick("继续", "Resume") : Pick("暂停", "Pause") : Pick("朗读", "Read");
        StopReadingButton.IsVisible = playing;
        StopReadingButton.Content = Pick("停止", "Stop");
        TranslateInputButton.Content = Pick("翻译", "Translate");
        TranslateInputButton.IsEnabled = text && !busy && !_dictating && !string.IsNullOrWhiteSpace(SourceTextBox.Text);
        CopyOutputButton.IsEnabled = !text || _spokenResult != null || (_incomplete && !string.IsNullOrEmpty(TranslationTextBox.Text));
        CopyAllButton.IsEnabled = !text || CopyOutputButton.IsEnabled || _incomplete;
        AutomationProperties.SetName(DictateButton, DictateLabel.Text!);
        AutomationProperties.SetName(ReadAloudButton, ReadAloudLabel.Text!);
        ToolTip.SetTip(TranslateInputButton, "Ctrl+Enter");
        if (_inputOnly) ResultHeading.Text = Pick("输入翻译", "Text translation");
    }

    private async Task SubmitAsync()
    {
        if (TranslateInputButton.IsEnabled && InputRequested != null && SourceTextBox.Text is { } original)
            await InputRequested(original);
    }

    private async void TranslateInput_OnClick(object? sender, RoutedEventArgs e) => await SubmitAsync();
    private async void VoiceSettings_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_dictating) StopSpeech();
        else await OpenSpeechSettingsAsync();
    }

    private async Task OpenSpeechSettingsAsync()
    {
        StopSpeech();
        if (Speech != null) await new SpeechOptionsWindow(Speech).ShowDialog(this);
        RefreshSpeech();
    }

    private async void Dictate_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_dictating)
        {
            _phase = SpeechPhase.Recognizing;
            _session?.StopDictation();
            StatusText.Text = Pick("正在整理听写…", "Finishing dictation…");
            RefreshSpeech();
            return;
        }
        if (Speech == null) return;
        if (!Speech.Options.DictationEnabled || !Speech.Installed(Speech.Options.Dictation))
        { await OpenSpeechSettingsAsync(); return; }
        await RunSpeechAsync(Speech.Dictate(), true);
    }

    private async void ReadAloud_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_session != null)
        {
            _session.Pause(_paused = !_paused);
            StatusText.Text = _paused ? Pick("朗读已暂停", "Paused") : Pick("正在朗读", "Reading aloud");
            RefreshSpeech();
            return;
        }
        if (Speech == null || _spokenResult is not { } result) return;
        if (!Speech.Options.ReadingEnabled) { await OpenSpeechSettingsAsync(); return; }
        var pack = Speech.Options.Reading;
        if (SpeechOptions.Language(pack, result.TargetLanguage) == null)
        {
            StatusText.Text = SpeechOptions.Language(SpeechPack.QwenTts, result.TargetLanguage) != null
                ? Pick("请在语音设置中选择 Qwen3-TTS 朗读此语言。", "Select Qwen3-TTS in Voice for this language.")
                : Pick("暂无该语言的本地声音。", "No local voice for this language.");
            return;
        }
        if (!Speech.Installed(pack)) { await OpenSpeechSettingsAsync(); return; }
        await RunSpeechAsync(Speech.Speak(result.Text, result.TargetLanguage), false);
    }

    private void StopSpeech_OnClick(object? sender, RoutedEventArgs e) => StopSpeech();
    internal void StopSpeech()
    {
        if (_session == null) return;
        var old = _session;
        _session = null;
        _paused = _dictating = false;
        old.Dispose();
        StatusText.Text = Pick("语音已停止", "Speech stopped");
        RefreshSpeech();
    }

    private async Task RunSpeechAsync(ISpeechSession session, bool dictation)
    {
        StopSpeech();
        SpeechStarting?.Invoke();
        var start = SourceTextBox.SelectionStart;
        var end = SourceTextBox.SelectionEnd;
        _session = session;
        _dictating = dictation;
        _phase = SpeechPhase.Loading;
        StatusText.Text = Pick("正在加载本地语音包…", "Loading local speech model…");
        RefreshSpeech();
        var updates = new SessionProgress(value =>
        {
            if (session != _session || _phase == SpeechPhase.Recognizing) return;
            _phase = value.Phase;
            StatusText.Text = value.Phase switch
            {
                SpeechPhase.Listening => Pick($"正在听 · {value.Seconds}s · ", $"Listening · {value.Seconds}s · ") + value.Text,
                SpeechPhase.Speaking => Pick("正在朗读", "Reading aloud"),
                _ => Pick("正在整理听写…", "Finishing dictation…")
            };
            RefreshSpeech();
        });
        try
        {
            await session.RunAsync(updates, CancellationToken.None);
            if (_session != session) return;
            StopSpeech();
            if (!dictation) { StatusText.Text = Pick("朗读完毕", "Finished reading"); return; }
            if (string.IsNullOrWhiteSpace(updates.Result))
            { StatusText.Text = Pick("未识别到语音，原文保持不变。", "No speech detected. Text unchanged."); return; }
            SourceTextBox.Focus();
            SourceTextBox.SelectionStart = start;
            SourceTextBox.SelectionEnd = end;
            SourceTextBox.SelectedText = updates.Result;
            StatusText.Text = Pick("听写完成 · 校对后按 Ctrl+Enter 翻译", "Check the text, then press Ctrl+Enter to translate");
        }
        catch
        {
            if (_session != session) return;
            StopSpeech();
            StatusText.Text = dictation
                ? Pick("听写失败，请检查麦克风权限、设备和语音包。", "Check microphone access, input device and model.")
                : Pick("朗读失败，请检查输出设备及语音包。Qwen3-TTS 需要 AVX2。", "Check audio output and model. Qwen3-TTS needs AVX2.");
        }
    }

    private sealed class SessionProgress(Action<SpeechProgress> show) : IProgress<SpeechProgress>
    {
        public string Result { get; private set; } = "";
        public void Report(SpeechProgress value)
        {
            if (value.Phase == SpeechPhase.Finished) Result = value.Text;
            else Dispatcher.UIThread.Post(() => show(value));
        }
    }
}
