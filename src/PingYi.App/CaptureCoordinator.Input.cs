using PingYi.Core;
using PingYi.Infrastructure;
using static PingYi.App.CaptureUiText;

namespace PingYi.App;

public sealed partial class CaptureCoordinator
{
    private ResultWindow? _inputWindow;
    internal ResultWindow? CurrentInput => _inputWindow;
    private IEnumerable<ResultWindow> AllResults() =>
        _pinnedWindows.Append(_resultWindow).Append(_inputWindow).OfType<ResultWindow>().Distinct();
    internal bool HasPendingInput => AllResults().Any(window => window.HasPendingInput);

    public void OpenInput(IMainWindowShell? shell)
    {
        if (services.IsInitialSetupActive || services.IsShuttingDown || IsCapturingScreen || _disposeState != 0) return;
        _mainWindow = shell;
        if (_inputWindow != null) { _inputWindow.ShowCurrent(); return; }
        _inputWindow = CreateResultWindow();
        _inputWindow.ShowInput();
    }

    private async Task TranslateInputAsync(ResultWindow window, string original)
    {
        var operation = BeginOperation(window);
        if (operation == null) return;
        var entered = false;
        try
        {
            window.BeginInputTranslation();
            await _operationGate.WaitAsync(operation.Token);
            entered = true;
            EnsureCurrent(operation);
            var settings = services.Settings;
            var translator = services.TaskTranslator(settings);
            var endpoint = ConfigurationRouting.Resolve(settings, ModelTasks.Translation).Settings.CustomTranslationEndpoint;
            var local = Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) && uri.IsLoopback;
            if (translator.Metadata.Location == ProviderExecutionLocation.Cloud ||
                (translator.Metadata.Location == ProviderExecutionLocation.Configurable && !local))
            {
                var service = uri?.Host ?? translator.Metadata.DisplayName;
                var message = Pick($"将本次原文发送至 {service} 进行翻译。不会发送录音或截图。仅授权本次。",
                    $"Send the current text to {service} for translation this time only. No audio or image will be sent.");
                var answer = await AutomaticConsentWindow.ConfirmAsync(window, message, operation.Token, textOnly: true);
                EnsureCurrent(operation);
                if (answer != RemoteCaptureConsentChoice.AllowOnce)
                { window.SetAnalysisCancelled(CaptureUiText.NotSent); return; }
            }
            if (settings != services.Settings) { window.SetError(CaptureUiText.SettingsChanged, true); return; }
            if (RuntimePolicy.UsesManagedRuntime(settings))
            {
                await WithTimeoutAsync(token => WaitForModelAsync(operation, window, token), ManagedRuntimeTimeout,
                    operation.Token, "managed_runtime_timeout", UiText.Get("String.ModelStartTimeout"));
                EnsureCurrent(operation);
                if (settings != services.Settings) { window.SetError(CaptureUiText.SettingsChanged, true); return; }
            }
            await TranslateCurrentAsync(operation, window, settings, translator, original, null);
        }
        catch (OperationCanceledException) when (operation.Token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (IsCurrent(operation)) window.SetError(UiText.Error(error), keepSource: true);
        }
        finally { if (entered) _operationGate.Release(); EndOperation(operation); }
    }
}
