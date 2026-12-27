using PingYi.Core;

namespace PingYi.Infrastructure;

public sealed partial class ManagedModelService
{
    // An ASR request shares the runtime installation, not the translator's HTTP endpoint.
    // Keep the long-lived translation model available during microphone capture.
    private readonly SemaphoreSlim _dictationGate = new(1, 1);
    private volatile string? _dictationBackend;

    internal async Task<IReadOnlyList<SpeechComputeDevice>> SpeechDevicesAsync(AppSettings settings,
        CancellationToken token, string? onlyBackend = null)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
        var ct = lifetime.Token;
        ct.ThrowIfCancellationRequested();
        var (backend, selection, translation) = TranslationPreference(settings);
        var installed = ManagedRuntimeBackends.All.Where(b => b.Id is not ("auto" or "cpu")
                && (onlyBackend == null || b.Id == onlyBackend))
            .Select(b => Runtimes.Find(b.Id)).OfType<InstalledRuntime>().ToArray();
        if (installed.Length == 0) return [];
        // On a system with only the bundled Vulkan provider no second OS scan is needed.
        var hardware = installed.Length > 1 ? await Runtimes.DetectAsync(false, ct).ConfigureAwait(false) : [];
        var order = RuntimeHardwarePolicy.Recommend(hardware, OperatingSystem.IsWindows()).ToList();
        var groups = await Task.WhenAll(installed.Select(async runtime =>
        {
            try
            {
                var inventory = await Runtimes.ListDevicesAsync(runtime, ct).ConfigureAwait(false);
                var priority = order.IndexOf(runtime.Backend);
                return SpeechInventory(runtime.Backend, inventory, backend, selection, translation,
                    priority < 0 ? order.Count : priority);
            }
            catch (Exception e) when (!ct.IsCancellationRequested && e is ProviderException or IOException or
                InvalidOperationException or System.ComponentModel.Win32Exception or TimeoutException or OperationCanceledException)
            {
                // A broken optional runtime must not hide the other backends or prevent CPU use.
                return Array.Empty<SpeechComputeDevice>();
            }
        })).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return groups.SelectMany(devices => devices).ToArray();
    }

    internal (string? Backend, string Selection, RuntimeDevice? Device) TranslationPreference(AppSettings settings)
    {
        if (HasRunningOwnedBackend && _runningBackendId is { } backend)
            return (backend, _runningSelection, _runningDevice);
        return (settings.ManagedRuntimeBackend, settings.ManagedRuntimeDevice, null);
    }

    // Device indices and names differ between qwentts.cpp and llama.cpp. Only follow an
    // unambiguous physical card, then re-resolve its native pin inside the isolated worker.
    internal static IReadOnlyList<SpeechComputeDevice> MatchVoiceDevices(
        IReadOnlyList<SpeechComputeDevice> native, IReadOnlyList<SpeechComputeDevice> llama,
        string? backend, RuntimeDevice? running)
    {
        var marked = llama.Where(d => d.TranslationDevice).Take(2).ToArray();
        var name = running?.Name ?? (marked.Length == 1 ? marked[0].Name : null);
        bool Matches(SpeechComputeDevice d) => d.Backend == "vulkan" &&
            string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase);
        bool unique = name != null && native.Count(Matches) == 1;
        return native.Select(d => d.Backend != "vulkan" ? d : d with
        {
            TranslationDevice = unique && Matches(d),
            TranslationOnCpu = backend == "cpu"
        }).ToArray();
    }

    internal static SpeechComputeDevice[] SpeechInventory(string backend, IReadOnlyList<RuntimeDevice> inventory,
        string? preferredBackend, string selection, RuntimeDevice? running, int priority)
    {
        return inventory.Where(d => d.IsHardwareGpu && d.Backend == backend).Select(device =>
        {
            var gpu = SpeechComputeDevice.FromRuntime(device, inventory);
            var preferred = running != null
                ? running.Backend == device.Backend && running.Id == device.Id && running.Name == device.Name
                : selection != "auto" ? selection == gpu.Key : preferredBackend == device.Backend;
            return gpu with
            {
                TranslationDevice = preferred, TranslationOnCpu = preferredBackend == "cpu",
                BackendPriority = priority
            };
        }).ToArray();
    }

    internal async Task WithDictationAsync(AppSettings settings, string choice, string modelFolder,
        Func<LlamaAsrSession, string, CancellationToken, Task> use, CancellationToken token)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
        var ct = lifetime.Token;
        await _dictationGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var automatic = SpeechComputeDevice.IsAutomatic(choice);
            var pinned = RuntimeDeviceChoice.TryParse(choice, out var selectedBackend, out _, out _);
            if (!(automatic || pinned || choice == "cpu")) throw new SpeechDeviceUnavailableException();
            var inventory = choice == "cpu" ? [] :
                await SpeechDevicesAsync(settings, ct, pinned ? selectedBackend : null).ConfigureAwait(false);
            var selected = SpeechComputeDevice.Resolve(SpeechPack.QwenAsr, choice, inventory);
            LlamaAsrSession session;
            try { session = await LoadAsync(selected).ConfigureAwait(false); }
            catch (Exception e) when (selected != null && !ct.IsCancellationRequested &&
                e is InvalidOperationException or IOException or TimeoutException)
            {
                if (!automatic) throw new SpeechDeviceUnavailableException();
                selected = null;
                session = await LoadAsync(null).ConfigureAwait(false);
            }

            // Never retry after capture has begun. A retry would reopen the microphone.
            await using (session.ConfigureAwait(false))
                await use(session, selected?.Label ?? "CPU", ct).ConfigureAwait(false);
        }
        finally
        {
            _dictationBackend = null;
            _dictationGate.Release();
        }

        async Task<LlamaAsrSession> LoadAsync(SpeechComputeDevice? selected)
        {
            var backend = selected?.Backend ?? "cpu";
            InstalledRuntime runtime;
            // Register before launch, under the same gate as translation startup and removal.
            await _operationGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                ct.ThrowIfCancellationRequested();
                runtime = Runtimes.Find(backend) ?? throw new SpeechDeviceUnavailableException();
                _dictationBackend = backend;
            }
            finally { _operationGate.Release(); }
            return await LlamaAsrSession.StartAsync(runtime.Executable, modelFolder, selected?.HardwareId, ct)
                .ConfigureAwait(false);
        }
    }
}
