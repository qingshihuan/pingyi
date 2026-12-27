using PingYi.Core;
using PingYi.Infrastructure;

namespace PingYi.App;

public sealed partial class AppServices : IAsyncDisposable
{
    private readonly HttpClient _httpClient;
    private readonly HttpClient _inferenceClient;
    private readonly HttpClient _imageAnalysisClient = new(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = Timeout.InfiniteTimeSpan };
    private ManagedModelProgress? _managedProgress;
    public IImageAnalysisProvider CreateImageAnalyzer(AppSettings snapshot) => TaskImageAnalyzer(snapshot, CapturePurpose.DescribeImage);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly object _managedRuntimeLock = new();
    private readonly SemaphoreSlim _settingsTransitionGate = new(1, 1);
    private readonly TaskCompletionSource _disposeCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task<ProviderAvailability> _managedRuntimeStartupTask = Task.FromResult(ProviderAvailability.Available);
    private CancellationTokenSource? _managedRuntimeStartupCancellation;
    private string _managedRuntimeConfiguration = string.Empty;
    private int _disposeState;
    private BrowserBridgeServer? _browserBridge;

    public void StartBrowserBridge()
    {
        if (_browserBridge is not null) return;
        var handler = new BrowserTranslationService( async token => { await WaitForManagedRuntimeAsync(token); }, TaskTranslator, TaskOcr);
        _browserBridge = new BrowserBridgeServer(BrowserWire.PipeName(AppEdition.IsComplete ? "complete" : "standard"),
            async (request, token) =>
            {
                if (request.Operation == "status") return new BrowserResponse(true, Status: handler.GetStatus(Settings));
                await _settingsTransitionGate.WaitAsync(token);
                try { return await handler.HandleAsync(request, Settings, token); }
                finally { _settingsTransitionGate.Release(); }
            });
    }

    internal AppServices(AppDataPaths paths, ISettingsStore settingsStore, ISecretStore secretStore,
        AppSettings settings, IGlobalHotkeyService hotkeyService,
        IScreenCaptureService screenCaptureService, IImageCropper imageCropper, HttpClient httpClient,
        IQrCodeDecoder? qrCodeDecoder = null, HttpMessageHandler? inferenceHandler = null)
    {
        Paths = paths; SettingsStore = settingsStore; SecretStore = secretStore; Settings = settings;
        HotkeyService = hotkeyService; ScreenCaptureService = screenCaptureService;
        ImageCropper = imageCropper; _httpClient = httpClient;
        QrCodeDecoder = qrCodeDecoder ?? new ZxingQrCodeDecoder();
        _inferenceClient = new HttpClient(inferenceHandler ?? new SocketsHttpHandler
            { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(8) }) { Timeout = Timeout.InfiniteTimeSpan };
        ManagedModels = new ManagedModelService(paths);
        _speech = new SpeechProvider(paths, ManagedModels, () => Settings);
        UpdateService = new GitHubReleaseUpdateService(httpClient);

    }

    public bool IsShuttingDown => Volatile.Read(ref _disposeState) != 0;
    public AppDataPaths Paths { get; }
    public ISettingsStore SettingsStore { get; }
    public ISecretStore SecretStore { get; }
    private AppSettings _settings = new();
    public AppSettings Settings
    {
        get => _settings;
        private set
        {
            if (_settings == value) return;
            _settings = value;
            RuntimeStatusChanged?.Invoke(this, EventArgs.Empty);
        }
    }
    internal event EventHandler? RuntimeStatusChanged;
    public string? ConfigurationCredentialWarning { get; private set; }
    public IGlobalHotkeyService HotkeyService { get; }
    public IScreenCaptureService ScreenCaptureService { get; }
    public IImageCropper ImageCropper { get; }
    public IQrCodeDecoder QrCodeDecoder { get; }
    public ManagedModelService ManagedModels { get; }
    private readonly SpeechProvider _speech;
    public ISpeechProvider Speech => _speech;
    public GitHubReleaseUpdateService UpdateService { get; }
    public Task<ProviderAvailability> ManagedRuntimeStartupTask
    {
        get { lock (_managedRuntimeLock) return _managedRuntimeStartupTask; }
    }

    public ITranslationProvider CaptureTranslator(AppSettings snapshot) => TaskTranslator(snapshot);
    public IOcrProvider CaptureOcr(AppSettings snapshot) => TaskOcr(snapshot);

    public static async Task<AppServices> CreateAsync(CancellationToken cancellationToken = default)
    {
        var paths = new AppDataPaths();
        var settingsStore = new JsonSettingsStore(paths);
        var settings = await settingsStore.LoadAsync(cancellationToken).ConfigureAwait(false);
        var secretStore = new PlatformSecretStore(paths);
        string? credentialWarning = null;
        try { settings = await ConfigurationSecrets.ImportLegacyAsync(settings, secretStore, cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            // Retain the pending flag and legacy key; a temporarily locked vault must not prevent startup.
            credentialWarning = "独立服务密钥迁移未完成；旧配置保留，请解锁安全存储后重启，或在配置中心重新填写密钥。 / Service key migration is pending; unlock the OS vault and restart, or enter the key in Configuration center.";
        }
        var httpClient = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };
        httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("PingYi/0.1");
        return new AppServices(paths, settingsStore, secretStore, settings,
            GlobalHotkeyServiceFactory.Create(), ScreenCaptureServiceFactory.Create(), new SkiaImageCropper(), httpClient)
            { ConfigurationCredentialWarning = credentialWarning };
    }

    public async Task SaveSettingsAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposeState) != 0) return;
        if (IsRuntimeMaintenance) throw new ProviderException("runtime_maintenance", "正在切换／卸载后端，请完成后再保存设置。 / Finish runtime maintenance before saving settings.");
        var normalized = ConfigurationMigration.Upgrade(settings).Normalize();
        normalized.ModelConfiguration!.Validate();
        await _settingsTransitionGate.WaitAsync(cancellationToken);
        try
        {
            if (Volatile.Read(ref _disposeState) != 0) return;
            var previous = Settings;
            await SettingsStore.SaveAsync(normalized, cancellationToken);
            Settings = normalized;
            // Saving configuration is not a request to load a multi-gigabyte model.
            // Remaining managed tasks start it on demand. Retire an unused owned runtime.
            if (!RuntimePolicy.UsesAnyManagedRuntime(Settings) && RuntimePolicy.UsesAnyManagedRuntime(previous))
            {
                var previousStartup = InvalidateManagedRuntimeStartup();
                CancelAndRelease(previousStartup.Cancellation, previousStartup.Task);
                await ManagedModels.StopAsync(_lifetime.Token);
            }
        }
        finally { _settingsTransitionGate.Release(); }
    }

    public async Task<ProviderAvailability> WaitForManagedRuntimeAsync(CancellationToken cancellationToken = default,
        bool forImageAnalysis = false, IProgress<ManagedModelProgress>? progress = null)
    {
        while (true)
        {
            if (IsRuntimeMaintenance) throw new ProviderException("runtime_maintenance", "正在切换运行后端，请稍后重试。 / Runtime maintenance in progress; retry shortly.");
            if (Volatile.Read(ref _disposeState) != 0) throw new ObjectDisposedException(nameof(AppServices));
            var settings = Settings;
            if (!(forImageAnalysis ? RuntimePolicy.HasConfiguredManagedRuntime(settings) : RuntimePolicy.UsesManagedRuntime(settings)))
                return ProviderAvailability.Available;
            if (!ManagedMultimodalModels.TryGet(settings.ManagedModelPackageId, out var model))
                throw new ProviderException("managed_runtime_unavailable", "未找到已配置的本机大模型。请在设置中重新选择模型。");
            WarmManagedRuntimeIfConfigured(forImageAnalysis);
            var expectedConfiguration = BuildManagedRuntimeConfiguration(model, settings);
            string configuration;
            Task<ProviderAvailability> startupTask;
            lock (_managedRuntimeLock) { configuration = _managedRuntimeConfiguration; startupTask = _managedRuntimeStartupTask; }
            var wait = startupTask.WaitAsync(cancellationToken);
            while (!wait.IsCompleted && progress is not null)
            {
                if (Volatile.Read(ref _managedProgress) is { } update) progress.Report(update);
                await Task.WhenAny(wait, Task.Delay(1000, cancellationToken));
                cancellationToken.ThrowIfCancellationRequested();
            }
            var availability = await wait;
            if (Volatile.Read(ref _disposeState) != 0) throw new ObjectDisposedException(nameof(AppServices));
            lock (_managedRuntimeLock)
            {
                if (!ReferenceEquals(startupTask, _managedRuntimeStartupTask) ||
                    !string.Equals(configuration, _managedRuntimeConfiguration, StringComparison.Ordinal) ||
                    !string.Equals(configuration, expectedConfiguration, StringComparison.Ordinal)) continue;
            }
            var current = Settings;
            if (!(forImageAnalysis ? RuntimePolicy.HasConfiguredManagedRuntime(current) : RuntimePolicy.UsesManagedRuntime(current)))
                return ProviderAvailability.Available;
            if (!ManagedMultimodalModels.TryGet(current.ManagedModelPackageId, out var currentModel) ||
                !string.Equals(BuildManagedRuntimeConfiguration(currentModel, current), expectedConfiguration, StringComparison.Ordinal)) continue;
            if (!availability.IsAvailable)
                throw new ProviderException("managed_runtime_unavailable", availability.Message ?? "本机大模型服务无法启动。");
            return availability;
        }
    }

    private void WarmManagedRuntimeIfConfigured(bool forImageAnalysis = false)
    {
        if (Volatile.Read(ref _disposeState) != 0 || IsRuntimeMaintenance) return;
        var settings = Settings;
        if (!(forImageAnalysis ? RuntimePolicy.HasConfiguredManagedRuntime(settings) : RuntimePolicy.UsesManagedRuntime(settings)) ||
            !ManagedMultimodalModels.TryGet(settings.ManagedModelPackageId, out var model)) return;
        var configuration = BuildManagedRuntimeConfiguration(model, settings);
        CancellationTokenSource? previousCancellation;
        Task<ProviderAvailability>? previousTask;
        lock (_managedRuntimeLock)
        {
            if (Volatile.Read(ref _disposeState) != 0) return;
            if (string.Equals(_managedRuntimeConfiguration, configuration, StringComparison.Ordinal) && !_managedRuntimeStartupTask.IsCompleted) return;
            previousCancellation = _managedRuntimeStartupCancellation;
            previousTask = _managedRuntimeStartupTask;
            _managedRuntimeStartupCancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            _managedRuntimeConfiguration = configuration;
            _managedRuntimeStartupTask = StartManagedRuntimeCoreAsync(model, settings.ManagedRuntimeBackend, settings.ManagedRuntimeDevice, _managedRuntimeStartupCancellation.Token);
        }
        CancelAndRelease(previousCancellation, previousTask);
    }

    private static string BuildManagedRuntimeConfiguration(ManagedMultimodalModel model, AppSettings settings) =>
        $"{model.Id}|{ManagedRuntimeBackends.Normalize(settings.ManagedRuntimeBackend)}|{settings.ManagedRuntimeDevice}";
    private (CancellationTokenSource? Cancellation, Task<ProviderAvailability> Task) InvalidateManagedRuntimeStartup()
    {
        lock (_managedRuntimeLock)
        {
            var previous = (_managedRuntimeStartupCancellation, _managedRuntimeStartupTask);
            _managedRuntimeStartupCancellation = null; _managedRuntimeConfiguration = string.Empty;
            _managedRuntimeStartupTask = Task.FromResult(ProviderAvailability.Available);
            return previous;
        }
    }
    private static void CancelAndRelease(CancellationTokenSource? cancellation, Task<ProviderAvailability>? task)
    {
        if (cancellation is null) return;
        cancellation.Cancel();
        if (task is null || task.IsCompleted) { cancellation.Dispose(); return; }
        _ = task.ContinueWith(static (_, state) => ((CancellationTokenSource)state!).Dispose(), cancellation,
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
    private async Task<ProviderAvailability> StartManagedRuntimeCoreAsync(ManagedMultimodalModel model, string backend, string device,
        CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(ManagedRuntimeReadiness.OperationTimeout);
        try
        {
            Volatile.Write(ref _managedProgress, null);
            await ManagedModels.EnsureStartedAsync(model, backend, progress: new Progress<ManagedModelProgress>(value => Volatile.Write(ref _managedProgress, value)),
                cancellationToken: deadline.Token, deviceSelection: device);
            return ProviderAvailability.Available;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { return new ProviderAvailability(false, "本机大模型启动超时，请在设置中检查运行状态。"); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        { return new ProviderAvailability(false, "本机大模型启动已取消。"); }
        catch (Exception exception) { return new ProviderAvailability(false, exception.Message); }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.CompareExchange(ref _disposeState, 1, 0) != 0) { await _disposeCompletion.Task; return; }
        Exception? failure = null;
        try
        {
            await ShutdownWork.RunAllAsync(
                () => _lifetime.CancelAsync(),
                () => _speech.DisposeAsync().AsTask(),
                () => ManagedModels.DisposeAsync().AsTask(),
                async () =>
                {
                    var previous = InvalidateManagedRuntimeStartup();
                    CancelAndRelease(previous.Cancellation, previous.Task);
                    await previous.Task;
                },
                () => _browserBridge?.DisposeAsync().AsTask() ?? Task.CompletedTask,
                () => HotkeyService.DisposeAsync().AsTask(),
                async () => { await _settingsTransitionGate.WaitAsync(); _settingsTransitionGate.Release(); },
                async () => { await _initialModelGate.WaitAsync(); _initialModelGate.Release(); });
        }
        catch (Exception error) { failure = error; }
        finally
        {
            _httpClient.Dispose(); _inferenceClient.Dispose(); _imageAnalysisClient.Dispose();
            Volatile.Write(ref _disposeState, 2);
            if (failure is null) _disposeCompletion.TrySetResult();
            else _disposeCompletion.TrySetException(failure);
        }
        await _disposeCompletion.Task;
    }
}
