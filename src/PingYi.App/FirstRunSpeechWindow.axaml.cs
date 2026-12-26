using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using PingYi.Core;
using static PingYi.App.CaptureUiText;
using static PingYi.App.SpeechPackText;

namespace PingYi.App;

internal sealed partial class FirstRunSpeechWindow : Window
{
    private readonly ISpeechProvider _speech;
    private readonly SpeechOptions _original;
    private readonly SpeechOptions _recommended;
    private readonly bool _supportsQwenVoice;
    private CancellationTokenSource? _operation;
    private bool _closed;
    internal Task OperationTask { get; private set; } = Task.CompletedTask;

    private sealed record Choice(SpeechPack Pack, string Text)
    {
        public override string ToString() => Text;
    }

    internal FirstRunSpeechWindow(ISpeechProvider speech, SpeechHardware hardware)
    {
        _speech = speech;
        _original = speech.Options;
        _recommended = hardware.Recommend();
        _supportsQwenVoice = hardware.SupportsAvx2;
        InitializeComponent();
        Title = Pick("截屏释义 · 开始使用", "Screen Insight · Get started");
        StepsHost.Content = new SetupSteps(speech: true);
        Heading.Text = Pick("语音听写与朗读", "Dictation and read aloud");
        Optional.Text = Pick("可选", "Optional");
        Privacy.Text = Pick("语音在本机处理，录音不会保存。", "Speech runs locally. Recordings are never saved.");
        DictationLabel.Text = Pick("语音听写", "Dictation");
        ReadingLabel.Text = Pick("译文朗读", "Read translations aloud");
        Recommendation.Text = Pick("本机推荐  ", "Recommended  ") +
            $"{SpeechPackText.Name(_recommended.Dictation)} + {SpeechPackText.Name(_recommended.Reading)}";
        HardwareHint.Text = Hardware(hardware);
        ApplyRecommendation.Content = Pick("使用推荐", "Use these");
        SkipButton.Content = Pick("跳过，开始使用", "Skip and start");
        AutomationProperties.SetName(DictationPack, Pick("听写语言包", "Dictation model"));
        AutomationProperties.SetName(ReadingPack, Pick("朗读语音包", "Voice model"));
        AutomationProperties.SetName(EnableDictation, DictationLabel.Text);
        AutomationProperties.SetName(EnableReading, ReadingLabel.Text);
        foreach (var control in new Control[] { DictationPack, ReadingPack, EnableDictation, EnableReading,
                     SkipButton, ApplyButton, ApplyRecommendation })
            AutomationProperties.SetAutomationId(control, control.Name);

        FitLayout(Width, Height);
        SizeChanged += (_, e) => FitLayout(e.NewSize.Width, e.NewSize.Height);
        var initial = SpeechSetup.InitialSelection(speech, hardware);
        EnableDictation.IsChecked = initial.DictationEnabled;
        EnableReading.IsChecked = initial.ReadingEnabled;
        SetChoices(initial);
        EnableDictation.IsCheckedChanged += (_, _) => Refresh();
        EnableReading.IsCheckedChanged += (_, _) => Refresh();
        DictationPack.SelectionChanged += (_, _) => Refresh();
        ReadingPack.SelectionChanged += (_, _) => Refresh();
        Refresh();

        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || DictationPack.IsDropDownOpen || ReadingPack.IsDropDownOpen) return;
            e.Handled = true;
            Close();
        };
        Closed += (_, _) => { _closed = true; _operation?.Cancel(); };
        Opened += (_, _) =>
        {
            if (Screens.ScreenFromWindow(this) is { } display)
            {
                var area = display.WorkingArea;
                var scale = display.Scaling;
                var maximum = Math.Max(MinHeight, Math.Floor(area.Height / scale) - 52);
                if (Height > maximum)
                {
                    Height = maximum;
                    Position = new PixelPoint(Position.X, area.Y + (int)(8 * scale));
                }
            }
            SkipButton.Focus();
        };
    }

    private void FitLayout(double width, double height)
    {
        var narrow = width < 520;
        var compact = height < 440;
        Layout.Margin = new Thickness(narrow ? 16 : 28, compact ? 12 : 22);
        Options.Spacing = compact ? 8 : 14;
        Footer.Spacing = compact || _operation != null ? 6 : 10;
        DictationRow.Margin = ReadingRow.Margin = new Thickness(narrow ? 10 : 18, compact ? 8 : 14);
        DictationRow.ColumnSpacing = ReadingRow.ColumnSpacing = narrow ? 8 : 14;
        DictationPack.FontSize = ReadingPack.FontSize = narrow ? 12 : 14;
        Heading.FontSize = compact || narrow ? 22 : 26;
        SkipButton.FontSize = ApplyButton.FontSize = narrow ? 14 : 15;
    }

    private void SetChoices(SpeechOptions selection)
    {
        Choice Item(SpeechPack pack) => new(pack, Describe(pack, _speech.Inspect(pack)));
        DictationPack.ItemsSource = new[] { Item(SpeechPack.XAsr), Item(SpeechPack.QwenAsr) };
        ReadingPack.ItemsSource = _supportsQwenVoice ? new[] { Item(SpeechPack.Melo), Item(SpeechPack.QwenTts) }
            : new[] { Item(SpeechPack.Melo) };
        Select(selection);
    }

    private void Select(SpeechOptions selection)
    {
        DictationPack.SelectedIndex = selection.Dictation == SpeechPack.QwenAsr ? 1 : 0;
        ReadingPack.SelectedIndex = selection.Reading == SpeechPack.QwenTts ? 1 : 0;
    }

    private void UseRecommendation(object? sender, RoutedEventArgs e)
    {
        var chosen = Selection;
        Select(chosen with
        {
            Dictation = chosen.DictationEnabled ? _recommended.Dictation : chosen.Dictation,
            Reading = chosen.ReadingEnabled ? _recommended.Reading : chosen.Reading
        });
    }
    private void Skip(object? sender, RoutedEventArgs e) => Close();

    private SpeechOptions Selection => _original with
    {
        DictationEnabled = EnableDictation.IsChecked == true,
        ReadingEnabled = EnableReading.IsChecked == true,
        Dictation = ((Choice)DictationPack.SelectedItem!).Pack,
        Reading = ((Choice)ReadingPack.SelectedItem!).Pack
    };

    private void Refresh()
    {
        if (_closed || DictationPack.SelectedItem == null || ReadingPack.SelectedItem == null) return;
        var chosen = Selection;
        var idle = _operation == null;
        EnableReading.IsEnabled = EnableDictation.IsEnabled = idle;
        DictationPack.IsEnabled = idle && chosen.DictationEnabled;
        ReadingPack.IsEnabled = idle && chosen.ReadingEnabled;
        ApplyRecommendation.IsVisible = idle && ((chosen.DictationEnabled && chosen.Dictation != _recommended.Dictation)
            || (chosen.ReadingEnabled && chosen.Reading != _recommended.Reading));
        Footer.Spacing = idle && Bounds.Height >= 440 ? 10 : 6;
        InstallProgress.IsVisible = !idle;
        HintIcon.IsVisible = idle;
        ApplyButton.IsEnabled = idle;
        if (!idle)
        {
            ApplyButton.Content = Pick("正在安装…", "Installing…");
            return;
        }
        var missing = SpeechSetup.Selected(chosen).Select(_speech.Inspect).Where(pack => !pack.Installed).ToArray();
        var remaining = missing.Sum(pack => pack.RemainingBytes);
        ApplyButton.Content = missing.Length == 0 ? Pick("保存并开始使用", "Save and start")
            : remaining == 0 ? Pick("校验并启用", "Verify and enable")
            : Pick($"下载并启用 · {Size(remaining)}", $"Download · {Size(remaining)}");
        SetHint(Pick("跳过后可在「通用设置」中开启。", "You can enable speech later in General settings."));
    }

    private void SetHint(string text, bool error = false)
    {
        Hint.Text = text;
        ThemeResources.Use(Hint, TextBlock.ForegroundProperty, error ? "DangerTextBrush" : "SecondaryTextBrush");
    }

    private void Apply(object? sender, RoutedEventArgs e)
    {
        if (_operation == null && !_closed) OperationTask = InstallAndSaveAsync();
    }

    private async Task InstallAndSaveAsync()
    {
        var selection = Selection;
        using var stop = _operation = new CancellationTokenSource();
        var token = stop.Token;
        var failed = "";
        var current = "";
        try
        {
            var missing = SpeechSetup.Selected(selection).Where(p => !_speech.Installed(p)).ToArray();
            InstallProgress.Value = 0;
            Refresh();
            for (var i = 0; i < missing.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                var pack = missing[i];
                var index = i;
                current = SpeechPackText.Name(pack);
                var step = missing.Length > 1 ? $"{i + 1}/{missing.Length}  " : "";
                SetHint(step + Pick($"正在准备 {current}…", $"Preparing {current}…"));
                var progress = new Progress<double>(fraction =>
                {
                    if (_closed || _operation != stop || index != i) return;
                    InstallProgress.Value = (index + fraction) / missing.Length;
                    Hint.Text = step + (fraction >= .95
                        ? Pick($"正在校验并安装 {current}…", $"Verifying and installing {current}…")
                        : Pick($"正在下载 {current}  {fraction / .95:P0}", $"Downloading {current}  {fraction / .95:P0}")
                          + " · " + SpeechPackText.Source(_speech));
                });
                await _speech.InstallAsync(pack, progress, token);
                token.ThrowIfCancellationRequested();
                if (!_speech.Installed(pack)) throw new InvalidDataException();
            }
            current = "";
            token.ThrowIfCancellationRequested();
            if (_speech.Options != _original)
            {
                failed = Pick("语音偏好已在其他窗口更改，请跳过后在通用设置中调整。",
                    "Voice settings changed elsewhere. Skip and review them under General.");
                return;
            }
            _speech.Save(selection);
            Close();
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception)
        {
            failed = current.Length > 0
                ? Pick($"{current} 安装失败，可重试或跳过。翻译模型已就绪。",
                    $"{current} failed to install. Retry or skip. Translation is ready.")
                : Pick("语音设置保存失败，可重试或跳过。", "Could not save voice settings. Retry or skip.");
        }
        finally
        {
            _operation = null;
            if (!_closed)
            {
                SetChoices(selection);
                Refresh();
                if (failed.Length > 0) SetHint(failed, true);
            }
        }
    }
}
