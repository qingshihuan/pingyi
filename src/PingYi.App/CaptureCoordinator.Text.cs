using PingYi.Core;

namespace PingYi.App;

public sealed partial class CaptureCoordinator
{
    private readonly OcrRetryCache _ocrRetryCache = new();
    private async Task ProcessTextAsync(OperationContext operation, ResultWindow window, ImageFrame image)
    {
        window.SetLoading(CaptureUiText.Pick("正在检查当前模型…", "Checking the current model…"), "");
        var settings = services.Settings;
        var ocr = services.TaskOcr(settings);
        var translator = services.TaskTranslator(settings);
        var privacy = UiText.IsEnglish ? $"Current model: {ocr.Metadata.DisplayName}\nRemote requests send the selected image and recognized text to this service."
            : $"当前模型：{ocr.Metadata.DisplayName}\n远程请求会向此服务发送所选图片与识别文字。";
        var label = ocr.Metadata.DisplayName;
        if (HasRemoteProvider(settings, ocr.Metadata, translator.Metadata))
        {
            var approved = await services.AuthorizeRemoteCaptureAsync(settings,
                token => AutomaticConsentWindow.ConfirmAsync(window, privacy, token), operation.Token);
            if (approved is null)
            {
                EnsureCurrent(operation);
                window.SetAnalysisCancelled(CaptureUiText.NotSent);
                return;
            }
            settings = approved;
            EnsureCurrent(operation);
            if (services.Settings != settings) { window.SetError(CaptureUiText.SettingsChanged); return; }
        }
        if (RuntimePolicy.UsesManagedRuntime(settings))
        {
            try
            {
                window.SetLoading(UiText.Get("String.ModelLoadingWait"), privacy);
                using (CaptureTiming.Current?.Measure(services.ManagedModels.HasRunningOwnedBackend
                    ? "model_ready_warm" : "model_ready_cold"))
                    await WithTimeoutAsync(token => WaitForModelAsync(operation, window, token), ManagedRuntimeTimeout,
                        operation.Token, "managed_runtime_timeout", UiText.Get("String.ModelStartTimeout"));
                EnsureCurrent(operation);
                if (services.Settings != settings) { window.SetError(CaptureUiText.SettingsChanged); return; }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception error) { EnsureCurrent(operation); window.SetError(VisionErrors.Describe(error)); return; }
        }
        window.SetLoading(UiText.IsEnglish ? $"Recognizing with {label}…" : $"正在使用 {label} 识别…", privacy);
        OcrResult result;
        var reused = _ocrRetryCache.TryGetForTranslationRetry(image, settings, out var retryOcr, out var retryLabel);
        if (reused) { result = retryOcr; label = retryLabel; }
        else
        try
        {
            ProviderAvailability availability;
            using (CaptureTiming.Current?.Measure("model_probe"))
                availability = await WithTimeoutAsync(token => ocr.GetAvailabilityAsync(token).AsTask(), AvailabilityTimeout,
                    operation.Token, "ocr_availability_timeout", "OCR 引擎状态检查超时。");
            EnsureCurrent(operation);
            if (!availability.IsAvailable) throw new ProviderException("ocr_unavailable", availability.Message ?? "OCR 引擎不可用。");
            using (CaptureTiming.Current?.Measure("ocr"))
                result = await WithTimeoutAsync(token => ocr.RecognizeAsync(image, new OcrOptions(settings.SourceLanguage), token),
                    OcrTimeout, operation.Token, "ocr_timeout", "文字识别超时，请缩小截图范围后重试。");
            EnsureCurrent(operation);
            if (string.IsNullOrWhiteSpace(result.PlainText)) throw new ProviderException("no_text", "所选区域中没有识别到文字。");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error) { EnsureCurrent(operation); window.SetError(UiText.Error(error)); return; }
        EnsureCurrent(operation);
        window.SetSource(result, label);
        if (result.IsTruncated) return;
        _ocrRetryCache.Remember(image, settings, result, label);
        await TranslateCurrentAsync(operation, window, settings, translator, result.PlainText, result.DetectedLanguage, image);
    }

    private async Task TranslateCurrentAsync(OperationContext operation, ResultWindow window, AppSettings settings,
        ITranslationProvider translator, string original, string? detected, ImageFrame? image = null)
    {
        try
        {
            var route = TextProcessing.ResolveTranslationLanguages(settings.SourceLanguage, settings.TargetLanguage,
                detected, original, translator.Metadata.SupportedLanguages.Count > 2);
            var request = new TranslationRequest(original, route.SourceLanguage, route.TargetLanguage);
            TranslationResult translated;
            using (CaptureTiming.Current?.Measure("translation"))
                translated = await WithTimeoutAsync(token => translator.TranslateAsync(request, token), TranslationTimeout,
                    operation.Token, "translation_timeout", "翻译等待超时，请重试。");
            EnsureCurrent(operation);
            if (image != null && !translated.IsTruncated) _ocrRetryCache.MarkTranslationComplete(image);
            window.SetTranslation(translated, translator.Metadata.DisplayName);

        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error) { EnsureCurrent(operation); window.SetError(UiText.Error(error), keepSource: true); }
    }

    internal static bool HasRemoteProvider(AppSettings settings, params ProviderMetadata[] providers) =>
        providers.Any(provider => provider.Location == ProviderExecutionLocation.Cloud ||
            (provider.Location == ProviderExecutionLocation.Configurable && !new Uri(ConfigurationRouting.Resolve(settings, ModelTasks.Ocr).Settings.CustomTranslationEndpoint).IsLoopback));
}
