using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using PingYi.Core;

namespace PingYi.Infrastructure;

public sealed record ManagedModelProgress(
    string Phase,
    string Message,
    long BytesCompleted,
    long TotalBytes,
    bool IsIndeterminate = false,
    double? ElapsedSeconds = null)
{
    public double Percentage => TotalBytes <= 0
        ? 0
        : Math.Clamp(BytesCompleted * 100d / TotalBytes, 0, 100);
}

public sealed record ManagedModelStatus(
    bool IsInstalled,
    bool HasPartialDownload,
    string Message,
    string DirectoryPath);

public sealed partial class ManagedModelService : IAsyncDisposable
{
    private static readonly Uri ManagedModelsEndpoint = new("http://127.0.0.1:18080/v1/models");
    private static readonly Uri ManagedHealthEndpoint = new("http://127.0.0.1:18080/health");
    private readonly AppDataPaths _paths;
    private readonly HttpClient _downloadClient;
    private readonly HttpClient _probeClient;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _operationGate = new(1, 1);
    private readonly TaskCompletionSource _disposeCompletion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ConcurrentQueue<string> _recentServerErrors = new();
    private Process? _ownedProcess;
    private OwnedProcessScope? _ownedProcessScope;
    private Task[] _outputReaders = [];
    private string? _runningModelId;
    private string? _runningBackendId;
    private RuntimeDevice? _runningDevice;
    private string _runningSelection = "auto";
    private string? _runningExecutable;
    private string? _runningInventory;
    public RuntimeManager Runtimes { get; }
    public string CurrentRuntimeDescription { get; private set; } = "未启动 / Not running";
    private int _disposeState;

    public ManagedModelService(AppDataPaths paths)
    {
        _paths = paths;
        Runtimes = new RuntimeManager(paths);
        _downloadClient = new HttpClient
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        _downloadClient.DefaultRequestHeaders.UserAgent.ParseAdd("PingYi-Complete/0.2");
        _probeClient = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(2)
        };
    }

    public bool IsCompleteEdition => AppEdition.IsComplete;

    public bool HasBundledRuntime => GetRuntimeCandidates().Count > 0;

    public string GetModelDirectory(ManagedMultimodalModel model) =>
        Path.Combine(_paths.ManagedModelDirectory, model.Id);

    public async Task<ManagedModelStatus> GetStatusAsync(
        ManagedMultimodalModel model,
        CancellationToken cancellationToken = default)
    {
        var directory = GetModelDirectory(model);
        var modelValid = await IsFileValidAsync(
            Path.Combine(directory, model.ModelFile.FileName),
            model.ModelFile,
            cancellationToken);
        var projectorValid = await IsFileValidAsync(
            Path.Combine(directory, model.ProjectorFile.FileName),
            model.ProjectorFile,
            cancellationToken);
        var hasPartial = File.Exists(Path.Combine(directory, model.ModelFile.FileName + ".partial")) ||
                         File.Exists(Path.Combine(directory, model.ProjectorFile.FileName + ".partial"));

        return modelValid && projectorValid
            ? new ManagedModelStatus(true, hasPartial, "模型与视觉组件均已通过 SHA-256 校验", directory)
            : new ManagedModelStatus(
                false,
                hasPartial,
                hasPartial ? "发现未完成下载，可继续断点续传" : "尚未下载",
                directory);
    }

    public async Task DownloadAsync(
        ManagedMultimodalModel model,
        IProgress<ManagedModelProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposeState) != 0, this);
        using var operationCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _lifetime.Token);
        cancellationToken = operationCancellation.Token;
        await _operationGate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposeState) != 0, this);
            EnsureCompleteRuntimeAvailable();
            var directory = GetModelDirectory(model);
            Directory.CreateDirectory(directory);

            var files = new[] { model.ModelFile, model.ProjectorFile };
            long completedBefore = 0;
            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var destination = Path.Combine(directory, file.FileName);
                if (await IsFileValidAsync(destination, file, cancellationToken))
                {
                    completedBefore += file.Size;
                    progress?.Report(new ManagedModelProgress(
                        "download",
                        $"{file.FileName} 已存在并通过校验",
                        completedBefore,
                        model.TotalSize));
                    continue;
                }

                await DownloadFileAsync(
                    _downloadClient, model.BuildDownloadUri(file),
                    destination,
                    file,
                    completedBefore,
                    model.TotalSize,
                    progress,
                    cancellationToken);
                completedBefore += file.Size;
            }

            progress?.Report(new ManagedModelProgress(
                "complete",
                "模型下载完成并通过 SHA-256 校验",
                model.TotalSize,
                model.TotalSize));
        }
        finally
        {
            _operationGate.Release();
        }
    }

    public async Task<string> EnsureStartedAsync(
        ManagedMultimodalModel model,
        IProgress<ManagedModelProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        await EnsureStartedAsync(
            model,
            ManagedRuntimeBackends.Default.Id,
            progress,
            cancellationToken);

    public async Task<string> EnsureStartedAsync(
        ManagedMultimodalModel model,
        string backendId,
        IProgress<ManagedModelProgress>? progress = null,
        CancellationToken cancellationToken = default,
        string deviceSelection = "auto")
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposeState) != 0, this);
        using var operationCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _lifetime.Token);
        cancellationToken = operationCancellation.Token;
        await _operationGate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposeState) != 0, this);
            EnsureCompleteRuntimeAvailable();
            var normalizedBackend = ManagedRuntimeBackends.Normalize(backendId);
            if (deviceSelection != "auto" && !RuntimeDeviceChoice.TryParse(deviceSelection, out _, out _, out _))
                throw new ProviderException("runtime_device_invalid", "执行显卡设置无效，请重新检测。");
            var runtimeInventory = string.Join('|', ManagedRuntimeBackends.All.Where(b => b.Id != "auto")
                .Select(b => Runtimes.Find(b.Id)?.Executable ?? ""));
            // A live owned process has already loaded verified weights. Reuse it
            // without re-reading GiB from disk. A restart still verifies every file.
            if (_ownedProcess is { HasExited: false } && _runningSelection == deviceSelection &&
                _runningInventory == runtimeInventory &&
                string.Equals(_runningModelId, model.Id, StringComparison.OrdinalIgnoreCase) &&
                (normalizedBackend == ManagedRuntimeBackends.Auto.Id ||
                 string.Equals(_runningBackendId, normalizedBackend, StringComparison.OrdinalIgnoreCase)))
            {
                try
                {
                    // Do not kill a healthy loaded model because one status request was slow.
                    await WaitUntilReadyAsync(model, TimeSpan.FromSeconds(12), cancellationToken);
                    progress?.Report(new ManagedModelProgress("ready", "本机模型服务已经运行", model.TotalSize, model.TotalSize));
                    return CurrentRuntimeDescription;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (TimeoutException)
                {
                    throw new ProviderException("managed_runtime_busy",
                        "本机模型进程仍在运行，但状态检查暂时未响应。没有重启或重新加载模型，请稍后重试。");
                }
                catch (InvalidOperationException)
                {
                    await StopOwnedProcessCoreAsync();
                }
            }

            var status = await GetStatusAsync(model, cancellationToken);
            if (!status.IsInstalled)
            {
                throw new InvalidOperationException("模型文件尚未完整下载或校验失败。");
            }

            if (_ownedProcess is { HasExited: true })
            {
                await StopOwnedProcessCoreAsync();
            }

            if (await EndpointServesModelAsync(model.ModelAlias, cancellationToken))
            {
                await WaitUntilReadyAsync(model, TimeSpan.FromSeconds(12), cancellationToken);
                if (_ownedProcess is null && (deviceSelection != "auto" || normalizedBackend != ManagedRuntimeBackends.Auto.Id))
                    throw new ProviderException("runtime_external_device", "端口由外部服务提供，无法为它更换后端或执行显卡；请在该服务中设置或停止它后重试。");
                var ownedProcessMatches = _ownedProcess is not null && _runningSelection == deviceSelection &&
                                          _runningInventory == runtimeInventory &&
                                          string.Equals(_runningModelId, model.Id, StringComparison.OrdinalIgnoreCase) &&
                                          (normalizedBackend == ManagedRuntimeBackends.Auto.Id ||
                                           string.Equals(_runningBackendId, normalizedBackend, StringComparison.OrdinalIgnoreCase));
                if (_ownedProcess is null || ownedProcessMatches)
                {
                    progress?.Report(new ManagedModelProgress(
                        "ready",
                        "本机模型服务已经运行",
                        model.TotalSize,
                        model.TotalSize));
                    return _ownedProcess is null
                        ? "已连接正在运行的本机模型服务；其计算后端由该服务决定"
                        : CurrentRuntimeDescription;
                }

                await StopOwnedProcessCoreAsync();
            }
            else if (_ownedProcess is not null)
            {
                await StopOwnedProcessCoreAsync();
            }
            else if (await EndpointRespondsAsync(cancellationToken))
            {
                throw new InvalidOperationException(
                    "端口 18080 已被其他模型服务占用。请关闭该服务，或在高级设置中继续使用自定义接口。");
            }

            Exception? lastError = null;
            var hardware = normalizedBackend == "auto" ? await Runtimes.DetectAsync(false, cancellationToken) : [];
            var candidateIds = RuntimeHardwarePolicy.Candidates(normalizedBackend, deviceSelection, hardware, OperatingSystem.IsWindows());
            foreach (var candidateId in candidateIds)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var installed = Runtimes.Find(candidateId);
                if (installed is null) continue;
                var runtime = new RuntimeCandidate(installed.Executable, candidateId, installed.Tag);
                var backendName = DescribeBackend(candidateId);
                progress?.Report(new ManagedModelProgress(
                    "starting",
                    $"正在使用 {backendName} 后端加载模型…",
                    model.TotalSize,
                    model.TotalSize,
                    true));
                try
                {
                    if (runtime.IsGpu)
                    {
                        var devices = await GpuInventory.ListDevicesAsync(runtime.ExecutablePath, runtime.BackendId, cancellationToken);
                        var device = RuntimeDeviceChoice.Resolve(deviceSelection, runtime.BackendId, devices)
                            ?? throw new ProviderException("runtime_no_gpu", "此后端未枚举到可用显卡。");
                        runtime = runtime with { Device = device };
                    }
                    StartProcess(runtime, model);
                    await WaitUntilReadyAsync(model,
                        runtime.IsGpu ? ManagedRuntimeReadiness.VulkanTimeout : ManagedRuntimeReadiness.CpuTimeout,
                        cancellationToken, elapsed => progress?.Report(new ManagedModelProgress(
                            "starting", $"正在使用 {backendName} 后端加载模型（{elapsed.TotalSeconds:0} 秒）…可取消，冷启动可能较慢。",
                            0, 0, true, elapsed.TotalSeconds)));
                    _runningModelId = model.Id;
                    _runningBackendId = runtime.BackendId;
                    _runningDevice = runtime.Device;
                    _runningSelection = deviceSelection;
                    _runningExecutable = runtime.ExecutablePath;
                    _runningInventory = runtimeInventory;
                    CurrentRuntimeDescription = $"{backendName} · {runtime.Version}" +
                        (runtime.Device is null ? "" : $" · {runtime.Device.Id} · {runtime.Device.Name}") +
                        (lastError is null ? "" : " · 已回退 / fallback");
                    return CurrentRuntimeDescription;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    await StopOwnedProcessCoreAsync();
                    throw; // Explicit cancellation must never start the CPU fallback.
                }
                catch (Exception exception)
                {
                    lastError = exception;
                    await StopOwnedProcessCoreAsync();
                    if (runtime.IsGpu && normalizedBackend == ManagedRuntimeBackends.Auto.Id && deviceSelection == "auto")
                    {
                        progress?.Report(new ManagedModelProgress(
                            "fallback",
                            $"{backendName} 启动失败，正在尝试下一个兼容后端…",
                            model.TotalSize,
                            model.TotalSize,
                            true));
                    }
                }
            }

            throw new InvalidOperationException(
                $"无法启动内置 llama.cpp。{BuildServerErrorMessage(lastError)}",
                lastError);
        }
        finally
        {
            _operationGate.Release();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposeState) != 0, this);
        using var operationCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _lifetime.Token);
        cancellationToken = operationCancellation.Token;
        await _operationGate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposeState) != 0, this);
            await StopOwnedProcessCoreAsync();
        }
        finally
        {
            _operationGate.Release();
        }
    }

    internal static async Task DownloadFileAsync(
        HttpClient client, Uri source,
        string destination,
        ManagedModelFile expected,
        long completedBefore,
        long packageSize,
        IProgress<ManagedModelProgress>? progress,
        CancellationToken cancellationToken)
    {
        var partial = destination + ".partial";
        var existingLength = File.Exists(partial) ? new FileInfo(partial).Length : 0;
        if (existingLength >= expected.Size)
        {
            if (await IsFileValidAsync(partial, expected, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(partial, destination, true);
                progress?.Report(new ManagedModelProgress("verify", $"已校验 {expected.FileName}",
                    completedBefore + expected.Size, packageSize));
                return;
            }
            File.Delete(partial);
            existingLength = 0;
        }

        // Restart once if the server rejects the offset or sends a mismatched range.
        using var response = await OpenModelDownloadAsync(client, source, existingLength, expected.Size, cancellationToken);
        var append = existingLength > 0 && response.StatusCode == HttpStatusCode.PartialContent;
        EnsureFreeDiskSpace(expected.Size - existingLength, partial);
        if (!append) existingLength = 0;

        var mode = append ? FileMode.Append : FileMode.Create;
        await using (var output = new FileStream(
                         partial,
                         mode,
                         FileAccess.Write,
                         FileShare.Read,
                         1024 * 1024,
                         FileOptions.Asynchronous | FileOptions.SequentialScan))
        await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken))
        {
            var buffer = new byte[1024 * 1024];
            long downloaded = existingLength;
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            while (true)
            {
                idle.CancelAfter(TimeSpan.FromSeconds(45));
                int read;
                try { read = await input.ReadAsync(buffer, idle.Token); }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                { throw new IOException("模型下载超时，请重试以继续下载。 / Model download stalled. Retry to resume."); }
                idle.CancelAfter(Timeout.InfiniteTimeSpan);
                if (downloaded + read > expected.Size)
                    throw new InvalidDataException("模型下载超出预期大小。 / Model download exceeded its expected size.");
                if (read == 0)
                {
                    break;
                }

                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                downloaded += read;
                progress?.Report(new ManagedModelProgress(
                    "download",
                    $"正在下载 {expected.FileName}",
                    completedBefore + Math.Min(downloaded, expected.Size),
                    packageSize));
            }
        }

        var actualLength = new FileInfo(partial).Length;
        if (actualLength != expected.Size)
        {
            throw new IOException(
                $"{expected.FileName} 下载长度不完整（{actualLength:N0}/{expected.Size:N0} 字节），可再次点击继续下载。");
        }

        progress?.Report(new ManagedModelProgress(
            "verify",
            $"正在校验 {expected.FileName}…",
            completedBefore + expected.Size,
            packageSize,
            true));
        if (!await IsFileValidAsync(partial, expected, cancellationToken))
        {
            File.Delete(partial);
            throw new InvalidDataException($"{expected.FileName} 的 SHA-256 不匹配，已移除损坏文件，请重试。");
        }

        File.Move(partial, destination, true);
    }

    private static async Task<HttpResponseMessage> OpenModelDownloadAsync(
        HttpClient client, Uri source, long offset, long size, CancellationToken token)
    {
        while (true)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, source);
            if (offset > 0) request.Headers.Range = new RangeHeaderValue(offset, null);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(45));
            HttpResponseMessage response;
            try { response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            { throw new IOException("模型下载连接超时，请重试。 / Model download connection timed out."); }

            var status = response.StatusCode;
            var range = response.Content.Headers.ContentRange;
            var length = response.Content.Headers.ContentLength;
            if (status == HttpStatusCode.OK && (length is null || length == size)) return response;
            if (status == HttpStatusCode.PartialContent && range?.Unit == "bytes" &&
                range.From == offset && range.To == size - 1 && range.Length == size &&
                (length is null || length == size - offset)) return response;

            response.Dispose();
            if (offset > 0 && status is HttpStatusCode.RequestedRangeNotSatisfiable or HttpStatusCode.PartialContent)
            {
                offset = 0;
                continue;
            }
            if (status is HttpStatusCode.PartialContent or HttpStatusCode.OK)
                throw new InvalidDataException("模型下载长度或范围无效。 / Invalid model download range.");
            throw new HttpRequestException($"模型下载返回 HTTP {(int)status}。", null, status);
        }
    }

    private static async Task<bool> IsFileValidAsync(
        string path,
        ManagedModelFile expected,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(path) || new FileInfo(path).Length != expected.Size)
        {
            return false;
        }

        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            1024 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken);
        return string.Equals(Convert.ToHexString(hash), expected.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    private static void EnsureFreeDiskSpace(long remainingBytes, string directory)
    {
        var root = Path.GetPathRoot(Path.GetFullPath(directory));
        if (string.IsNullOrWhiteSpace(root))
        {
            return;
        }

        var available = new DriveInfo(root).AvailableFreeSpace;
        var required = (long)(remainingBytes * 1.1);
        if (available < required)
        {
            throw new IOException(
                $"磁盘空间不足：至少需要 {FormatBytes(required)}，当前可用 {FormatBytes(available)}。");
        }
    }

    private void EnsureCompleteRuntimeAvailable()
    {
        if (!IsCompleteEdition || !HasBundledRuntime)
        {
            throw new InvalidOperationException("此功能需要截屏释义完全版内置的 llama.cpp 运行时。");
        }
    }

    private IReadOnlyList<RuntimeCandidate> GetRuntimeCandidates() =>
        ManagedRuntimeBackends.All.Where(backend => backend.Id != "auto")
            .Select(backend => Runtimes.Find(backend.Id)).Where(runtime => runtime is not null)
            .Select(runtime => new RuntimeCandidate(runtime!.Executable, runtime.Backend, runtime.Tag)).ToArray();

    private void StartProcess(RuntimeCandidate runtime, ManagedMultimodalModel model)
    {
        _recentServerErrors.Clear();
        var directory = GetModelDirectory(model);
        var startInfo = new ProcessStartInfo
        {
            FileName = runtime.ExecutablePath,
            WorkingDirectory = Path.GetDirectoryName(runtime.ExecutablePath)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        RuntimeProcessProbe.ConfigureEnvironment(startInfo);
        if (runtime.Device is { } device)
        {
            AddArgument(startInfo, "--device", device.Id);
            AddArgument(startInfo, "--split-mode", "none");
        }
        AddArgument(startInfo, "-m", Path.Combine(directory, model.ModelFile.FileName));
        AddArgument(startInfo, "--mmproj", Path.Combine(directory, model.ProjectorFile.FileName));
        AddArgument(startInfo, "--alias", model.ModelAlias);
        AddArgument(startInfo, "--host", "127.0.0.1");
        AddArgument(startInfo, "--port", "18080");
        AddArgument(startInfo, "--ctx-size", "8192");
        AddArgument(startInfo, "--parallel", "1");
        AddArgument(startInfo, "--n-gpu-layers", runtime.IsGpu ? (runtime.Version == "bundled" ? "99" : "auto") : "0");
        AddArgument(startInfo, "--flash-attn", "auto");
        AddArgument(startInfo, "--reasoning", "off");
        AddArgument(startInfo, "--image-max-tokens", "1120");
        startInfo.ArgumentList.Add("--no-webui");
        startInfo.ArgumentList.Add("--log-disable");

        // No backend is allowed to outlive our ownership just because startup/teardown failed.
        _ownedProcessScope = OwnedProcessScope.Start(startInfo);
        var process = _ownedProcess = _ownedProcessScope.Process;
        _outputReaders = [
            ManagedServerDiagnostics.DrainAsync(process.StandardOutput, _recentServerErrors),
            ManagedServerDiagnostics.DrainAsync(process.StandardError, _recentServerErrors)
        ];
    }

    private static void AddArgument(ProcessStartInfo startInfo, string name, string value)
    {
        startInfo.ArgumentList.Add(name);
        startInfo.ArgumentList.Add(value);
    }

    private Task WaitUntilReadyAsync(
        ManagedMultimodalModel model, TimeSpan timeout, CancellationToken cancellationToken,
        Action<TimeSpan>? progress = null) =>
        ManagedRuntimeReadiness.WaitAsync(_probeClient, ManagedHealthEndpoint, ManagedModelsEndpoint,
            model.ModelAlias, () => _ownedProcess is { HasExited: true } process ? process.ExitCode : null,
            timeout, cancellationToken, progress);

    private async Task<bool> EndpointServesModelAsync(string expectedAlias, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _probeClient.GetAsync(ManagedModelsEndpoint, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return false;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                   document.RootElement.TryGetProperty("data", out var data) &&
                   data.ValueKind == JsonValueKind.Array &&
                   data.EnumerateArray().Any(item =>
                       item.ValueKind == JsonValueKind.Object &&
                       item.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String &&
                       string.Equals(id.GetString(), expectedAlias, StringComparison.OrdinalIgnoreCase));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or TaskCanceledException)
        {
            return false;
        }
    }

    private async Task<bool> EndpointRespondsAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _probeClient.GetAsync(ManagedModelsEndpoint, cancellationToken);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }

    private async Task StopOwnedProcessCoreAsync()
    {
        if (_ownedProcessScope is null) return; // An externally connected service is never owned.
        await _ownedProcessScope.StopAsync();
        _ownedProcessScope = null;
        _ownedProcess = null;
        _runningModelId = _runningBackendId = _runningExecutable = _runningInventory = null;
        _runningDevice = null;
        _runningSelection = "auto";
        CurrentRuntimeDescription = "已停止 / Stopped";
        try { await Task.WhenAll(_outputReaders).WaitAsync(TimeSpan.FromSeconds(2)); }
        catch (TimeoutException) { }
        _outputReaders = [];
    }

    private string BuildServerErrorMessage(Exception? exception)
    {
        var detail = _recentServerErrors.LastOrDefault();
        return !string.IsNullOrWhiteSpace(detail)
            ? detail
            : exception?.Message ?? "请确认显卡驱动正常，或重新安装完全版运行时。";
    }

    private static string FormatBytes(long bytes) => $"{bytes / 1024d / 1024d / 1024d:0.00} GiB";

    private static string DescribeBackend(string? backendId) => ManagedRuntimeBackends.Get(backendId).LocalizedDisplayName;

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.CompareExchange(ref _disposeState, 1, 0) != 0)
        {
            await _disposeCompletion.Task;
            return;
        }
        Exception? failure = null;
        try
        {
            await _lifetime.CancelAsync();
            await ShutdownWork.RunAllAsync(
                () => Runtimes.DisposeAsync().AsTask(),
                async () =>
                {
                    await _operationGate.WaitAsync();
                    try { await StopOwnedProcessCoreAsync(); }
                    finally { _operationGate.Release(); }
                });
        }
        catch (Exception error) { failure = error; }
        finally
        {
            _downloadClient.Dispose(); _probeClient.Dispose();
            Volatile.Write(ref _disposeState, 2);
            if (failure is null) _disposeCompletion.TrySetResult();
            else _disposeCompletion.TrySetException(failure);
        }
        await _disposeCompletion.Task;
    }

    private sealed record RuntimeCandidate(string ExecutablePath, string BackendId, string Version, RuntimeDevice? Device = null)
    {
        public bool IsGpu => BackendId != "cpu";
    }
}
