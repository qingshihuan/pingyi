using Avalonia.Threading;
using PingYi.Core;
using PingYi.Infrastructure;

namespace PingYi.App;

public sealed partial class CaptureCoordinator
{
    private Task RetryAsImageAnalysisAsync(ResultWindow window, CapturePurpose purpose) => RetrySelectionAsync(window, purpose);

    private void CancelForWindow(ResultWindow window)
    {
        OperationContext? operation;
        lock (_operationSync) operation = _currentOperation;
        if (ReferenceEquals(operation?.TargetWindow, window)) Cancel(operation);
    }

    private async Task<ProviderAvailability> WaitForModelAsync(OperationContext operation, ResultWindow window,
        CancellationToken token, bool forAnalysis = false)
    {
        var active = true;
        var progress = new Progress<ManagedModelProgress>(value =>
        {
            if (!active || !IsCurrent(operation)) return;
            window.UpdateLoadingStatus(value.Phase == "fallback"
                ? UiText.Get("String.ModelCpuFallback")
                : value.ElapsedSeconds is { } seconds
                    ? string.Format(UiText.Get("String.ModelLoadingElapsed"), (int)seconds)
                    : UiText.Get("String.ModelLoadingWait"));
        });
        try { return await services.WaitForManagedRuntimeAsync(token, forAnalysis, progress); }
        finally { active = false; }
    }

    private async Task ProcessImageAnalysisAsync(OperationContext operation, ResultWindow window, ImageFrame image)
    {
        var originalSettings = services.Settings;
        var purpose = window.Purpose;
        var language = UiText.CurrentLanguage;
        try
        {
            EnsureCurrent(operation);
            var resolved = ConfigurationRouting.Resolve(originalSettings, ModelTasks.ForPurpose(purpose));
            var snapshot = resolved.Settings;
            if (!AppSettings.TryParseChatCompletionsEndpoint(snapshot.CustomTranslationEndpoint, out var endpoint) ||
                string.IsNullOrWhiteSpace(snapshot.CustomTranslationModel) || !string.IsNullOrEmpty(endpoint.UserInfo))
                throw new ProviderException("image_analysis_configuration", UiText.Get("String.VisionConfiguration"));
            if (!AppSettings.IsChatCompletionsTransportAllowed(endpoint))
                throw new ProviderException("custom_endpoint_insecure_transport", UiText.Get("String.VisionHttps"));
            var privacy = endpoint.IsLoopback ? UiText.Get("String.VisionLocal")
                : string.Format(UiText.Get("String.VisionRemote"), endpoint.GetLeftPart(UriPartial.Authority));
            window.SetLoading(UiText.Get("String.AnalysisPreparing"), privacy);
            if (!endpoint.IsLoopback)
            {
                var approved = await services.AuthorizeRemoteCaptureAsync(originalSettings,
                    token => ImageAnalysisConsentWindow.ConfirmAsync(window, endpoint, snapshot.CustomTranslationModel, token), operation.Token);
                if (approved is null)
                {
                    EnsureCurrent(operation);
                    window.SetAnalysisCancelled(UiText.Get("String.VisionNotSent"));
                    return;
                }
                originalSettings = approved;
            }
            EnsureCurrent(operation);
            if (resolved.IsManaged)
            {
                window.UpdateLoadingStatus(UiText.Get("String.ModelLoadingWait"));
                using var startupTiming = CaptureTiming.Current?.Measure(services.ManagedModels.HasRunningOwnedBackend
                    ? "model_ready_warm" : "model_ready_cold");
                await WithTimeoutAsync(token => WaitForModelAsync(operation, window, token, true), ManagedRuntimeTimeout, operation.Token,
                    "managed_runtime_timeout", UiText.Get("String.ModelStartTimeout"));
            }
            EnsureCurrent(operation);
            // Consent binds the complete frozen route, including profile, protocol and model.
            if (services.Settings != originalSettings)
                throw new ProviderException("image_analysis_configuration_changed", UiText.Get("String.VisionConfigurationChanged"));
            window.UpdateLoadingStatus(UiText.Get(purpose == CapturePurpose.DescribeImage
                ? "String.AnalysisDescribing" : "String.AnalysisPrompting"));
            using var inferenceTiming = CaptureTiming.Current?.Measure("image_analysis");
            var result = await services.TaskImageAnalyzer(originalSettings, purpose).AnalyzeAsync(image,
                new ImageAnalysisOptions(purpose, language), operation.Token);
            EnsureCurrent(operation);
            window.SetAnalysisResult(result);
        }
        catch (OperationCanceledException) when (operation.Token.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            EnsureCurrent(operation);
            window.SetError(VisionErrors.Describe(exception));
        }
    }
}
