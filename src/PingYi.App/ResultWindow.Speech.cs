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
    internal Func<string> ConfiguredSourceLanguage { get; init; } = () => LanguageCatalog.Auto;
    internal event Func<string, Task>? InputRequested;
    internal event Action? SpeechStarting;
    private enum SpeechAction { None, Dictation, Source, Translation }
    private SpeechAction _action;
    private bool IsDictating => _action == SpeechAction.Dictation;
    private bool _inputOnly, _dirty, _settingOriginal, _paused, _autoReadAfterSource;
    private string _sourceLanguage = LanguageCatalog.Auto;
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
            ResetSpeech();
            _dirty = true;
            _incomplete = false;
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
        try
        {
            SourceTextBox.Text = value;
            SourceTextBox.CaretIndex = value.Length;
            SourceTextBox.ClearSelection();
        }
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
        _sourceLanguage = LanguageCatalog.Auto;
        _spokenResult = null;
        _dirty = false;
    }

    private void ClearSpokenTranslation()
    {
        _autoReadAfterSource = false;
        _spokenResult = null;
        if (_action != SpeechAction.Source) StopSpeech();
    }

    internal void BeginInputTranslation()
    {
        ClearSpokenTranslation();
        _incomplete = false;
        TranslationTextBox.Text = "";
        RepairButton.IsVisible = false;
        PrivacyText.Text = InputPrivacy;
        UpdateLoadingStatus(Pick("正在翻译原文…", "Translating text…"));
    }

    private void RefreshSpeech()
    {
        var text = Purpose == CapturePurpose.TranslateText;
        var busy = ProcessingProgress.IsVisible;
        var hasSource = !string.IsNullOrWhiteSpace(SourceTextBox.Text);
        SourceTextBox.IsReadOnly = IsDictating;
        SourceTextBox.PlaceholderText = Pick("在此输入或粘贴，也可以点击听写", "Type, paste or select Dictate");
        ImageActionPanel.IsVisible = RetryButton.IsVisible = !_inputOnly;
        ImageActionPanel.IsEnabled = RetryButton.IsEnabled = !IsDictating && !_dirty;
        RetryButton.IsEnabled &= !busy;
        DictateButton.IsEnabled = !busy && (!IsDictating || _phase == SpeechPhase.Listening);
        DictateLabel.Text = IsDictating ? Pick("结束", "Finish") : Pick("听写", "Dictate");
        CancelDictationButton.IsVisible = IsDictating;
        AutomationProperties.SetName(CancelDictationButton, Pick("取消听写", "Cancel dictation"));
        VoiceSettingsButton.IsVisible = text;
        VoiceSettingsButton.IsEnabled = !IsDictating;
        VoiceSettingsLabel.Text = Pick("语音设置", "Voice");
        AutomationProperties.SetName(VoiceSettingsButton, Pick("语音设置", "Voice settings"));
        RefreshReading(SpeechAction.Source, ReadSourceButton, ReadSourceLabel, StopSourceReadingButton, hasSource);
        RefreshReading(SpeechAction.Translation, ReadAloudButton, ReadAloudLabel, StopReadingButton, _spokenResult != null && !busy);
        TranslateInputButton.IsVisible = text && (_inputOnly || !RepairButton.IsVisible || hasSource);
        CopyAllButton.IsVisible = !text || !RepairButton.IsVisible;
        TranslateInputButton.Content = Pick("翻译", "Translate");
        TranslateInputButton.IsEnabled = text && !busy && !IsDictating && hasSource;
        CopyOutputButton.IsEnabled = !text || _spokenResult != null || (_incomplete && !string.IsNullOrEmpty(TranslationTextBox.Text));
        CopyAllButton.IsEnabled = !text || CopyOutputButton.IsEnabled || _incomplete;
        AutomationProperties.SetName(DictateButton, DictateLabel.Text!);
        ToolTip.SetTip(TranslateInputButton, "Ctrl+Enter");
        if (_inputOnly) ResultHeading.Text = Pick("输入翻译", "Text translation");
    }

    private void RefreshReading(SpeechAction side, Button read, TextBlock label, Button stop, bool available)
    {
        var active = _action == side;
        var source = side == SpeechAction.Source;
        var subject = source ? Pick("原文", "source text") : Pick("译文", "translation");
        read.IsVisible = Purpose == CapturePurpose.TranslateText;
        read.IsEnabled = read.IsVisible && available && !IsDictating && (!active || _phase == SpeechPhase.Speaking);
        var verb = !active ? Pick("朗读", "Read") : _paused ? Pick("继续", "Resume") : Pick("暂停", "Pause");
        label.Text = verb;
        var name = Pick(verb + subject, $"{verb} {subject}");
        AutomationProperties.SetName(read, name);
        ToolTip.SetTip(read, source && !active
            ? Pick("朗读原文，选中文字时只读选中部分", "Read the source text or just the selected passage") : name);
        stop.IsVisible = active;
        stop.Content = Pick("停止", "Stop");
        AutomationProperties.SetName(stop, Pick($"停止朗读{subject}", $"Stop reading {subject}"));
    }

    private async Task SubmitAsync()
    {
        if (TranslateInputButton.IsEnabled && InputRequested != null && SourceTextBox.Text is { } original)
            await InputRequested(original);
    }

    private async void TranslateInput_OnClick(object? sender, RoutedEventArgs e) => await SubmitAsync();
    private async void VoiceSettings_OnClick(object? sender, RoutedEventArgs e)
    {
        if (!IsDictating) await OpenSpeechSettingsAsync();
    }

    private async Task OpenSpeechSettingsAsync()
    {
        StopSpeech();
        if (Speech != null) await new SpeechOptionsWindow(Speech).ShowDialog(this);
        RefreshSpeech();
    }

    private async void Dictate_OnClick(object? sender, RoutedEventArgs e)
    {
        if (IsDictating)
        {
            _phase = SpeechPhase.Recognizing;
            _session?.StopDictation();
            SetSpeechStatus(Pick("正在整理听写…", "Finishing dictation…"));
            RefreshSpeech();
            return;
        }
        if (Speech == null) return;
        if (!Speech.Options.DictationEnabled || Speech.Inspect(Speech.Options.Dictation) is not { Supported: true, Installed: true })
        { await OpenSpeechSettingsAsync(); return; }
        await RunSpeechAsync(Speech.Dictate(), SpeechAction.Dictation);
    }

    private async void ReadAloud_OnClick(object? sender, RoutedEventArgs e)
    {
        if (Purpose != CapturePurpose.TranslateText || Speech == null || IsDictating) return;
        var side = sender == ReadSourceButton ? SpeechAction.Source : SpeechAction.Translation;
        if (_action == side && _session != null)
        {
            if (_phase != SpeechPhase.Speaking) return;
            _session.Pause(_paused = !_paused);
            SetSpeechStatus(_paused ? Pick("朗读已暂停", "Paused") : ReadingStatus(side));
            RefreshSpeech();
            return;
        }
        string text, language;
        if (side == SpeechAction.Source)
        {
            var original = SourceTextBox.Text;
            if (string.IsNullOrWhiteSpace(original)) return;
            var selected = SourceTextBox.SelectedText;
            text = string.IsNullOrWhiteSpace(selected) ? original : selected;
            var configured = LanguageCatalog.NormalizeSource(ConfiguredSourceLanguage());
            var hint = configured == LanguageCatalog.Auto ? _sourceLanguage : configured;
            language = TextProcessing.ResolveSourceReadingLanguage(original, text, hint);
        }
        else if (_spokenResult is { } result && !ProcessingProgress.IsVisible)
        {
            text = result.Text;
            language = result.TargetLanguage;
        }
        else return;
        if (!Speech.Options.ReadingEnabled) { await OpenSpeechSettingsAsync(); return; }
        var pack = Speech.Options.Reading;
        if (SpeechOptions.Language(pack, language) == null)
        {
            SetSpeechStatus(SpeechOptions.Language(SpeechPack.QwenTts, language) != null
                ? Pick("请在语音设置中选择 Qwen3-TTS 朗读此语言。", "Select Qwen3-TTS in Voice for this language.")
                : Pick("暂无该语言的本地声音。", "No local voice for this language."));
            return;
        }
        if (!Speech.Installed(pack)) { await OpenSpeechSettingsAsync(); return; }
        await RunSpeechAsync(Speech.Speak(text, language), side);
    }

    private void TryAutoReadTranslation()
    {
        if (_spokenResult is not { } result || Purpose != CapturePurpose.TranslateText ||
            !IsVisible || WindowState == WindowState.Minimized || !IsEnabled || OwnedWindows.Count != 0 ||
            Speech is not { HasSavedOptions: true, Options: { ReadingEnabled: true, AutoReadTranslation: true } } voice ||
            SpeechOptions.Language(voice.Options.Reading, result.TargetLanguage) == null) return;
        if (_action == SpeechAction.Source)
        {
            // Only natural completion of this source session can start the pending translation.
            _autoReadAfterSource = true;
            return;
        }
        if (_session != null || voice.Busy) return;
        try
        {
            if (voice.Installed(voice.Options.Reading))
                _ = RunSpeechAsync(voice.Speak(result.Text, result.TargetLanguage), SpeechAction.Translation);
        }
        catch (Exception) { SetSpeechStatus(ReadingError); }
    }

    private static string ReadingError => Pick("朗读失败，请检查音频输出和语音设置中的朗读组件。",
        "Check audio output and the read-aloud components in Voice settings.");

    private static string ReadingStatus(SpeechAction side) => side == SpeechAction.Source
        ? Pick("正在朗读原文", "Reading source text") : Pick("正在朗读译文", "Reading translation");

    private void SetSpeechStatus(string message)
    {
        SpeechStatusText.Text = message;
        SpeechStatusText.IsVisible = message.Length > 0;
    }

    private void StopSpeech_OnClick(object? sender, RoutedEventArgs e) => StopSpeech();
    internal void StopSpeech()
    {
        _autoReadAfterSource = false;
        SetSpeechStatus("");
        if (_session == null) return;
        var old = _session;
        _session = null;
        _action = SpeechAction.None;
        _paused = false;
        old.Dispose();
        RefreshSpeech();
    }

    private async Task RunSpeechAsync(ISpeechSession session, SpeechAction action)
    {
        StopSpeech();
        SpeechStarting?.Invoke();
        var dictation = action == SpeechAction.Dictation;
        var start = SourceTextBox.SelectionStart;
        var end = SourceTextBox.SelectionEnd;
        _session = session;
        _action = action;
        _phase = SpeechPhase.Loading;
        var pack = dictation ? Speech?.Options.Dictation : Speech?.Options.Reading;
        var model = pack is { } selected ? SpeechPackText.Name(selected) : Pick("本地语音包", "local speech model");
        var loading = Pick($"正在加载 {model}", $"Loading {model}");
        SetSpeechStatus(loading + "…");
        RefreshSpeech();
        var updates = new SessionProgress(value =>
        {
            if (session != _session || _phase == SpeechPhase.Recognizing) return;
            _phase = value.Phase;
            var device = value.Device.Length > 0 ? " · " + value.Device : "";
            SetSpeechStatus(value.Phase switch
            {
                SpeechPhase.Loading => loading + device,
                SpeechPhase.Listening => Pick($"正在听 · {value.Seconds}s", $"Listening · {value.Seconds}s")
                    + device + (value.Text.Length > 0 ? " · " + value.Text : ""),
                SpeechPhase.Speaking => ReadingStatus(action) + device,
                _ => Pick("正在整理听写…", "Finishing dictation…")
            });
            RefreshSpeech();
        });
        try
        {
            await session.RunAsync(updates, CancellationToken.None);
            if (_session != session) return;
            var readNext = _autoReadAfterSource;
            StopSpeech();
            if (readNext) TryAutoReadTranslation();
            if (!dictation) return;
            if (string.IsNullOrWhiteSpace(updates.Result))
            { StatusText.Text = Pick("未识别到语音，原文保持不变。", "No speech detected. Text unchanged."); return; }
            SourceTextBox.Focus();
            SourceTextBox.SelectionStart = start;
            SourceTextBox.SelectionEnd = end;
            SourceTextBox.SelectedText = updates.Result;
            StatusText.Text = Pick("听写完成 · 校对后按 Ctrl+Enter 翻译", "Check the text, then press Ctrl+Enter to translate");
        }
        catch (Exception error)
        {
            if (_session != session) return;
            StopSpeech();
            SetSpeechStatus(error is SpeechDeviceUnavailableException ? SpeechOptionsWindow.DeviceError
                : pack == SpeechPack.QwenAsr
                    ? Pick("听写失败，请检查麦克风、听写模型和本地 llama.cpp 后端。", "Check the microphone, dictation model and local llama.cpp runtime.")
                : dictation ? Pick("听写失败，请检查麦克风权限、设备和语音包。", "Check microphone access, input device and model.")
                : ReadingError);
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
