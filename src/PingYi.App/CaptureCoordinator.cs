using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using PingYi.Core;
using PingYi.Infrastructure;

namespace PingYi.App;

public sealed partial class CaptureCoordinator(AppServices services) : IAsyncDisposable
{
    private const int MaximumPinnedWindows = 5;
    private static readonly TimeSpan AvailabilityTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan ManagedRuntimeTimeout = ManagedRuntimeReadiness.OperationTimeout;
    private static readonly TimeSpan OcrTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan TranslationTimeout = TimeSpan.FromMinutes(2);
    private readonly SemaphoreSlim _operationGate = new(1, 1);
    private readonly object _operationSync = new();
    private readonly HashSet<OperationContext> _operations = [];
    private readonly TaskCompletionSource _disposeCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly List<ResultWindow> _pinnedWindows = [];
    private readonly Dictionary<ResultWindow, ImageFrame> _windowImages = [];
    private ResultWindow? _resultWindow;
    internal ResultWindow? CurrentResult => _resultWindow;
    private IMainWindowShell? _mainWindow;
    private OperationContext? _currentOperation;
    private long _nextOperationId;
    private int _disposeState;
    public bool IsCapturingScreen { get; private set; }
    internal bool HasActiveOperation { get { lock (_operationSync) return _operations.Count != 0; } }

    public async Task StartCaptureAsync(IMainWindowShell? mainWindow, CapturePurpose purpose = CapturePurpose.Auto,
        CaptureTiming? timing = null)
    {
        if (!Enum.IsDefined(purpose)) throw new ArgumentOutOfRangeException(nameof(purpose));
        if (services.IsInitialSetupActive || services.IsShuttingDown) return;
        if (purpose == CapturePurpose.Auto && !services.Settings.AutomaticCaptureEnabled) purpose = CapturePurpose.TranslateText;
        timing ??= new CaptureTiming();
        using var timingScope = timing.Enter();
        var captureStartedAt = timing.StartedAt;
        timing.Mark("coordinator_entered");
        var operation = BeginOperation();
        if (operation is null) return;
        _mainWindow = mainWindow;
        var enteredGate = false;
        try
        {
            using (timing.Measure("operation_gate_wait"))
                await _operationGate.WaitAsync(operation.Token);
            enteredGate = true;
            CapturePerformance.Log("operation_gate_acquired", captureStartedAt);
            EnsureCurrent(operation);
            foreach (var existing in AllResults()) existing.StopSpeech();
            if (_resultWindow is { } current && (current.IsPinned || current.HasPendingInput))
            { ArchivePinnedWindow(current); _resultWindow = null; }
            var displays = mainWindow?.GetCaptureDisplays();
            timing.SetDisplays(displays?.Count ?? 0);
            var windows = Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
                ? desktop.Windows.ToList() : new List<Window>();
            if (mainWindow is Window shell) windows.Add(shell);
            windows.AddRange(_pinnedWindows);
            if (_inputWindow is not null) windows.Add(_inputWindow);
            if (_resultWindow is not null) windows.Add(_resultWindow);
            ImageFrame? image;
            IsCapturingScreen = true;
            try
            {
                image = await CaptureWindowScope.RunAsync(windows, DesktopCaptureBarrier.WaitAsync, async token =>
                    await CaptureSelectionRouter.SelectAsync(services.ScreenCaptureService,
                        async (frame, selectionToken) =>
                        {
                            EnsureCurrent(operation);
                            CapturePerformance.Log("desktop_frame_ready", captureStartedAt);
                            var captureDisplays = displays is { Count: > 0 } ? displays : new[] { new CaptureDisplay(frame.DesktopBounds, 1) };
                            var overlay = new CaptureOverlaySession(frame, captureDisplays, services.ImageCropper, captureStartedAt);
                            var selection = await overlay.ShowAndSelectAsync(selectionToken);
                            EnsureCurrent(operation);
                            return selection is null ? null : await Task.Run(() =>
                                services.ImageCropper.Crop(frame, selection.Value), selectionToken);
                        }, token), operation.Token, () => Volatile.Read(ref _disposeState) == 0, captureStartedAt);
            }
            finally { IsCapturingScreen = false; }
            EnsureCurrent(operation);
            if (image is null) return;
            var window = GetResultWindow();
            operation.TargetWindow = window;
            window.BeginPurpose(purpose);
            _windowImages[window] = image;
            window.ShowAt(image.DesktopBounds);
            using (timing.Measure("selection_to_result"))
                await ProcessAsync(operation, window, image);
        }
        catch (OperationCanceledException) when (operation.Token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (IsCurrent(operation))
            {
                if (operation.TargetWindow is { } result)
                    ShowProcessingError(result, error);
                else
                {
                    mainWindow?.Show(); mainWindow?.Activate();
                    mainWindow?.SetGlobalStatus(LinuxDesktopUi.DescribeError(error), true);
                }
            }
        }
        finally { if (enteredGate) _operationGate.Release(); EndOperation(operation); }
    }
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.CompareExchange(ref _disposeState, 1, 0) != 0) { await _disposeCompletion.Task; return; }
        OperationContext[] operations;
        lock (_operationSync) { _currentOperation = null; operations = _operations.ToArray(); }
        try
        {
            foreach (var operation in operations) Cancel(operation);
            await Task.WhenAll(operations.Select(operation => operation.Completion.Task));
            ResultWindow[] windows;
            lock (_operationSync)
            {
                windows = AllResults().ToArray();
                _pinnedWindows.Clear(); _resultWindow = null; _inputWindow = null; _windowImages.Clear();
            }
            foreach (var window in windows) window.ClosePermanently();
        }
        finally { Volatile.Write(ref _disposeState, 2); _disposeCompletion.TrySetResult(); }
    }
    private OperationContext? BeginOperation(ResultWindow? targetWindow = null)
    {
        OperationContext? previous;
        OperationContext operation;
        lock (_operationSync)
        {
            if (Volatile.Read(ref _disposeState) != 0 || services.IsInitialSetupActive || services.IsShuttingDown) return null;
            previous = _currentOperation;
            operation = new OperationContext(Interlocked.Increment(ref _nextOperationId), new CancellationTokenSource()) { TargetWindow = targetWindow };
            _currentOperation = operation; _operations.Add(operation);
        }
        Cancel(previous);
        if (previous?.TargetWindow is { } old && old != targetWindow && old.IsVisible)
            old.SetAnalysisCancelled(UiText.Get("String.ProcessingCancelled"));
        return operation;
    }
    private void EndOperation(OperationContext operation)
    {
        lock (_operationSync)
        {
            if (ReferenceEquals(_currentOperation, operation)) _currentOperation = null;
            _operations.Remove(operation);
        }
        operation.Cancellation.Dispose(); operation.Completion.TrySetResult();
    }
    private bool IsCurrent(OperationContext operation)
    {
        lock (_operationSync) return Volatile.Read(ref _disposeState) == 0 &&
            ReferenceEquals(_currentOperation, operation) && _currentOperation.Id == operation.Id && !operation.Token.IsCancellationRequested;
    }
    private void EnsureCurrent(OperationContext operation)
    { if (!IsCurrent(operation)) throw new OperationCanceledException(operation.Token); }
    private static void Cancel(OperationContext? operation)
    {
        if (operation is null) return;
        try { if (!operation.Cancellation.IsCancellationRequested) operation.Cancellation.Cancel(); }
        catch (ObjectDisposedException) { }
    }
    private ResultWindow GetResultWindow() => _resultWindow ??= CreateResultWindow();
    private ResultWindow CreateResultWindow()
    {
        var window = new ResultWindow
        {
            Speech = services.Speech,
            ConfiguredSourceLanguage = () => services.Settings.SourceLanguage
        };
        window.SpeechStarting += () => { foreach (var other in AllResults()) if (other != window) other.StopSpeech(); };
        window.InputRequested += text => TranslateInputAsync(window, text);
        window.RetryRequested += () => RetrySelectionAsync(window);
        window.AnalyzeRequested += purpose => RetryAsImageAnalysisAsync(window, purpose);
        window.CancelRequested += () => CancelForWindow(window);
        window.OpenSettingsRequested += () => _mainWindow?.OpenSettings();
        window.Dismissed += ResultWindow_OnDismissed;
        return window;
    }
    private void ArchivePinnedWindow(ResultWindow window)
    {
        if (!_pinnedWindows.Contains(window)) _pinnedWindows.Add(window);
        while (_pinnedWindows.Count > MaximumPinnedWindows)
        {
            var oldest = _pinnedWindows.FirstOrDefault(item => !item.HasPendingInput);
            if (oldest is null) break;
            _pinnedWindows.Remove(oldest); _windowImages.Remove(oldest); oldest.ClosePermanently();
        }
    }
    private void ResultWindow_OnDismissed(ResultWindow window)
    {
        OperationContext? operation;
        var discard = false;
        lock (_operationSync)
        {
            operation = _currentOperation;
            _windowImages.Remove(window);
            if (window.IsPinned || _pinnedWindows.Contains(window) || window == _inputWindow)
            {
                if (_inputWindow == window) _inputWindow = null;
                _pinnedWindows.Remove(window);
                if (ReferenceEquals(_resultWindow, window)) _resultWindow = null;
                discard = true;
            }
        }
        if (ReferenceEquals(operation?.TargetWindow, window)) Cancel(operation);
        if (discard) Dispatcher.UIThread.Post(window.ClosePermanently, DispatcherPriority.Background);
    }
    private async Task RetrySelectionAsync(ResultWindow window, CapturePurpose? requestedPurpose = null)
    {
        if (!_windowImages.TryGetValue(window, out var image)) return;
        // A retry of an automatic result remains automatic, including its upload confirmation.
        var purpose = requestedPurpose ?? window.RequestedPurpose;
        var operation = BeginOperation(window);
        if (operation is null) return;
        var timing = new CaptureTiming();
        using var timingScope = timing.Enter();
        var entered = false;
        try
        {
            window.BeginPurpose(purpose);
            window.SetLoading(CaptureUiText.Preparing, CaptureUiText.LocalProbePrivacy);
            await _operationGate.WaitAsync(operation.Token);
            entered = true;
            EnsureCurrent(operation);
            window.ShowCurrent();
            using (timing.Measure("retry_to_result"))
                await ProcessAsync(operation, window, image);
        }
        catch (OperationCanceledException) when (operation.Token.IsCancellationRequested) { }
        catch (Exception error) { if (IsCurrent(operation)) ShowProcessingError(window, error); }
        finally { if (entered) _operationGate.Release(); EndOperation(operation); }
    }
    private static void ShowProcessingError(ResultWindow window, Exception error)
    {
        window.SetError(error is ProviderException { Code: "current_model_missing" }
            ? CaptureUiText.Pick("请先在设置中选择已验证的模型，然后重试。", "Select a verified model in Settings, then retry.")
            : UiText.Error(error));
    }
    private async Task ProcessAsync(OperationContext operation, ResultWindow window, ImageFrame image)
    {
        switch (window.Purpose)
        {
            case CapturePurpose.Auto: await ProcessAutomaticAsync(operation, window, image); break;
            case CapturePurpose.DecodeQrCode: await ProcessQrCodeAsync(operation, window, image); break;
            case CapturePurpose.TranslateText: await ProcessTextAsync(operation, window, image); break;
            case CapturePurpose.DescribeImage:
            case CapturePurpose.ReconstructPrompt: await ProcessImageAnalysisAsync(operation, window, image); break;
            default: throw new ArgumentOutOfRangeException(nameof(window.Purpose));
        }
    }
    private static async Task<T> WithTimeoutAsync<T>(Func<CancellationToken, Task<T>> action,
        TimeSpan timeout, CancellationToken operationToken, string errorCode, string timeoutMessage)
    {
        using var phase = CancellationTokenSource.CreateLinkedTokenSource(operationToken);
        phase.CancelAfter(timeout);
        try
        {
            var result = await action(phase.Token);
            phase.Token.ThrowIfCancellationRequested();
            return result;
        }
        catch (OperationCanceledException error) when (!operationToken.IsCancellationRequested)
        { throw new ProviderException(errorCode, timeoutMessage, error); }
    }
    private sealed class OperationContext(long id, CancellationTokenSource cancellation)
    {
        public long Id { get; } = id;
        public CancellationTokenSource Cancellation { get; } = cancellation;
        public CancellationToken Token => Cancellation.Token;
        public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ResultWindow? TargetWindow { get; set; }
    }
}
