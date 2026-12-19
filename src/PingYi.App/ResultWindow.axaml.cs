using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using PingYi.Core;
using CorePixelRect = PingYi.Core.PixelRect;

namespace PingYi.App;

public partial class ResultWindow : Window
{
    private CorePixelRect _anchor;
    private bool _allowClose;
    private bool _incomplete;
    public ResultWindow()
    {
        InitializeComponent();
        InitializeAutomaticControls();
        UiText.Attach(this);
        InitializeSpeech();
        Closing += (_, e) =>
        {
            if (_allowClose) return;
            e.Cancel = true; Dismiss();
        };
        Opened += (_, _) => ClampToScreen();
    }
    public event Func<Task>? RetryRequested;
    public event Action? OpenSettingsRequested;
    public event Action<ResultWindow>? Dismissed;
    public bool IsPinned => PinButton.IsChecked == true;
    public void ShowAt(CorePixelRect anchor)
    {
        _anchor = anchor;
        Position = new PixelPoint(anchor.X, anchor.Y + anchor.Height + 10);
        if (!IsVisible) Show();
        Activate(); Dispatcher.UIThread.Post(ClampToScreen, DispatcherPriority.Loaded);
    }
    public void ShowCurrent()
    {
        if (!IsVisible) Show();
        Activate(); Dispatcher.UIThread.Post(ClampToScreen, DispatcherPriority.Loaded);
    }
    public void HideTemporarily() => Hide();
    public void ClosePermanently() { StopSpeech(); _allowClose = true; Close(); }
    public void SetLoading(string status, string privacy)
    {
        _incomplete = false;
        ClearQrResults();
        ResetSpeech();
        PrivacyText.Text = privacy; SetOriginal(""); TranslationTextBox.Text = string.Empty;
        RepairButton.IsVisible = false;
        SetStatusVisual(status, "SecondaryTextBrush", "BrandBrush", true);
    }
    public void SetSource(OcrResult result, string providerName)
    {
        SetOriginal(result.PlainText);
        if (result.IsTruncated)
        {
            TranslationTextBox.Text = string.Empty;
            SetIncomplete(CaptureUiText.Pick("识字结果不完整，已暂停翻译。请缩小选区重试。",
                "OCR was cut short. Translation paused. Try a smaller area."));
            return;
        }
        SetStatusVisual(UiText.IsEnglish ? $"{providerName} recognized the text · translating…" : $"{providerName} 已识别 · 正在翻译…",
            "SecondaryTextBrush", "BrandBrush", true);
    }
    public void SetTranslation(TranslationResult result, string providerName)
    {
        StopSpeech();
        _spokenResult = result.IsTruncated || string.IsNullOrWhiteSpace(result.Text) ? null : result;
        _dirty &= result.IsTruncated;
        TranslationTextBox.Text = result.Text;
        if (result.IsTruncated)
        {
            SetIncomplete(CaptureUiText.Pick("译文不完整。可复制已有内容或重试。",
                "Translation incomplete. Copy the partial text or retry."));
            return;
        }
        SetStatusVisual(UiText.IsEnglish ? $"Complete · {providerName}" : $"处理完成 · {providerName}", "SuccessTextBrush", "SuccessBrush", false);
    }
    private void SetIncomplete(string message)
    {
        _incomplete = true;
        SetStatusVisual(message, "WarningTextBrush", "WarningBrush", false);
        RepairButton.IsVisible = false;
    }
    public void SetError(string message, bool keepSource = false)
    {
        _spokenResult = null;
        if (!keepSource) SetOriginal("");
        TranslationTextBox.Text = keepSource ? UiText.T("翻译暂不可用，可复制上方原文或重新处理。") : string.Empty;
        RepairButton.IsVisible = true;
        SetStatusVisual(message, "DangerTextBrush", "DangerBrush", false);
    }
    private async void CopySourceButton_OnClick(object? sender, RoutedEventArgs e) =>
        await CopyAsync(SourceTextBox.Text ?? string.Empty, "原文已复制");
    private async void CopyTranslationButton_OnClick(object? sender, RoutedEventArgs e) =>
        await CopyAsync(TranslationTextBox.Text ?? string.Empty, Purpose == CapturePurpose.TranslateText ? "译文已复制"
            : UiText.Get(Purpose == CapturePurpose.DecodeQrCode ? "String.QrCopied" : "String.AnalysisCopied"));
    private async void CopyAllButton_OnClick(object? sender, RoutedEventArgs e) =>
        await CopyAsync(BuildCopyText(), Purpose == CapturePurpose.TranslateText ? "原文与译文已复制"
            : UiText.Get(Purpose == CapturePurpose.DecodeQrCode ? "String.QrCopied" : "String.AnalysisCopied"));
    private async Task CopyAsync(string text, string status)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(text);
            if (!_incomplete && !ProcessingProgress.IsVisible)
                SetStatusVisual(status, "SuccessTextBrush", "SuccessBrush", false);
        }
    }
    private async void RetryButton_OnClick(object? sender, RoutedEventArgs e)
    {
        var button = sender as Button;
        if (button is not null) button.IsEnabled = false;
        try { if (RetryRequested is not null) await RetryRequested.Invoke(); }
        finally { RefreshSpeech(); }
    }
    private void PinButton_OnClick(object? sender, RoutedEventArgs e)
    { Topmost = PinButton.IsChecked == true; PinButtonLabel.Text = UiText.T(Topmost ? "已固定" : "固定"); }
    private void CloseButton_OnClick(object? sender, RoutedEventArgs e) => Dismiss();
    private void RepairButton_OnClick(object? sender, RoutedEventArgs e) => OpenSettingsRequested?.Invoke();
    private void Dismiss() { StopSpeech(); Hide(); Dismissed?.Invoke(this); ClearDraft(); }
    private void SetStatusVisual(string message, string foregroundKey, string indicatorKey, bool isProcessing)
    {
        StatusText.Text = UiText.T(message);
        ThemeResources.Use(StatusText, TextBlock.ForegroundProperty, foregroundKey);
        ThemeResources.Use(ResultStatusIndicator, Border.BackgroundProperty, indicatorKey);
        ProcessingProgress.IsVisible = isProcessing;
        CancelProcessingButton.IsVisible = isProcessing;
        // A manual task change cancels/supersedes the current operation on the same screenshot.
        ImageActionPanel.IsEnabled = true;
        RetryButton.IsEnabled = !isProcessing;
        RefreshSpeech();
    }
    private void ClampToScreen()
    {
        var screen = Screens.ScreenFromPoint(new PixelPoint(_anchor.X, _anchor.Y)) ?? Screens.Primary;
        if (screen is null) return;
        var area = screen.WorkingArea;
        var width = (int)Math.Ceiling(Bounds.Width * screen.Scaling);
        var height = (int)Math.Ceiling(Bounds.Height * screen.Scaling);
        var x = Math.Clamp(Position.X, area.X, Math.Max(area.X, area.Right - width));
        var y = Math.Clamp(Position.Y, area.Y, Math.Max(area.Y, area.Bottom - height));
        Position = new PixelPoint(x, y);
    }
}
