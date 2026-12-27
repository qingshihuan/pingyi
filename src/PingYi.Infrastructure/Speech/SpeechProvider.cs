using System.Diagnostics;
using System.Text;
using PingYi.Core;

namespace PingYi.Infrastructure;

public sealed class SpeechProvider : ISpeechProvider, IAsyncDisposable
{
    private readonly SpeechPackages _packages;
    private readonly string _preferences;
    private readonly ManagedModelService? _models;
    private readonly Func<AppSettings> _settings = () => new AppSettings();
    private readonly bool _ownsModels;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly ShutdownOnce _shutdown = new();
    private readonly SemaphoreSlim _installation = new(1, 1);
    private const int Idle = -1;
    private int _installing = Idle;
    private volatile bool _usingHuggingFace;
    private volatile bool _installingVoiceRuntime;
    public bool InstallingVoiceRuntime => _installingVoiceRuntime;
    private volatile DictationActivity? _activeDictation;
    public DictationActivity? ActiveDictation => _activeDictation;
    public bool UsingHuggingFace => _usingHuggingFace;
    public SpeechPack? InstallingPack => Volatile.Read(ref _installing) switch
    {
        Idle => null,
        var value => (SpeechPack)value
    };
    public event EventHandler? DictationStatusChanged;
    private readonly SemaphoreSlim _audio = new(1, 1);
    public bool Busy => InstallingPack != null || _audio.CurrentCount == 0;
    public bool HasSavedOptions { get; private set; }
    public SpeechOptions Options { get; private set; } = new();

    public SpeechProvider(AppDataPaths paths) : this(paths, new ManagedModelService(paths), () => new AppSettings())
    { _ownsModels = true; }

    public SpeechProvider(AppDataPaths paths, ManagedModelService models, Func<AppSettings> settings)
        : this(paths.ConfigDirectory, paths.ModelDirectory)
    {
        _models = models;
        _settings = settings;
    }

    internal SpeechProvider(string configDirectory, string modelDirectory)
    {
        _packages = new(Path.Combine(modelDirectory, "speech"));
        _preferences = Path.Combine(configDirectory, "speech-options.txt");
        try
        {
            if (File.Exists(_preferences) && File.ReadAllLines(_preferences) is [var asr, var tts, var voice, var speed, .. var enabled]
                && Enum.TryParse<SpeechPack>(asr == "QwenAsrGguf" ? "QwenAsr" : asr, out var a)
                && Enum.TryParse<SpeechPack>(tts, out var t)
                && int.TryParse(speed, out var s))
            {
                // A v0.11.2 selection may refer to an existing or partially downloaded ONNX pack.
                // Leave the file untouched until the user explicitly saves a new choice.
                if (a == SpeechPack.QwenAsr && asr != "QwenAsrGguf")
                {
                    var legacy = _packages.Inspect(SpeechPack.QwenAsrOnnx);
                    if (legacy.Installed || legacy.RemainingBytes < legacy.TotalBytes)
                        a = SpeechPack.QwenAsrOnnx;
                }
                // Four-line v0.11.0 preferences have both actions available.
                Options = new SpeechOptions(a, t, voice, s)
                {
                    DictationEnabled = enabled is not ["0", _, ..],
                    ReadingEnabled = enabled is not [_, "0", ..],
                    DictationDevice = enabled.ElementAtOrDefault(2) ?? "auto",
                    ReadingDevice = enabled.ElementAtOrDefault(3) ?? "auto",
                    AutoReadTranslation = enabled.ElementAtOrDefault(4) != "0"
                }.Normalize();
                HasSavedOptions = true;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public void Save(SpeechOptions options)
    {
        var next = options.Normalize();
        var temp = _preferences + ".tmp";
        var asr = next.Dictation == SpeechPack.QwenAsr ? "QwenAsrGguf" : next.Dictation.ToString();
        var lines = new List<string> { asr, next.Reading.ToString(), next.Speaker, next.Speed.ToString() };
        // Keep the original 4/6/8-line formats unless the user opts out of automatic reading.
        var writeDevices = next.DictationDevice != "auto" || next.ReadingDevice != "auto" || !next.AutoReadTranslation;
        if (writeDevices || !next.DictationEnabled || !next.ReadingEnabled)
            lines.AddRange([next.DictationEnabled ? "1" : "0", next.ReadingEnabled ? "1" : "0"]);
        if (writeDevices) lines.AddRange([next.DictationDevice, next.ReadingDevice]);
        if (!next.AutoReadTranslation) lines.Add("0");
        File.WriteAllLines(temp, lines);
        File.Move(temp, _preferences, true);
        Options = next;
        HasSavedOptions = true;
        DictationStatusChanged?.Invoke(this, EventArgs.Empty);
    }
    public bool Installed(SpeechPack pack) => Inspect(pack) is { Installed: true, Supported: true };

    public async Task<IReadOnlyList<SpeechComputeDevice>> DetectDevicesAsync(CancellationToken token)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, token);
        var ct = lifetime.Token;
        var native = SpeechDeviceProbe.DetectAsync(ct);
        if (_models == null) return await native.ConfigureAwait(false);
        var settings = _settings();
        var llama = _models.SpeechDevicesAsync(settings, ct);
        await Task.WhenAll(native, llama).ConfigureAwait(false);
        var (backend, _, device) = _models.TranslationPreference(settings);
        return [.. await llama, .. ManagedModelService.MatchVoiceDevices(await native, await llama, backend, device)];
    }

    internal async Task<string> AutomaticVoiceDeviceAsync(CancellationToken ct)
    {
        if (_models == null) return "auto";
        var settings = _settings();
        var (backend, selection, device) = _models.TranslationPreference(settings);
        if (backend == "cpu") return "cpu";
        if (device == null && selection == "auto") return "auto";
        var native = await SpeechDeviceProbe.Probe("vulkan", ct).ConfigureAwait(false);
        var llama = device == null && RuntimeDeviceChoice.TryParse(selection, out var selected, out _, out _)
            ? await _models.SpeechDevicesAsync(settings, ct, selected).ConfigureAwait(false) : [];
        var devices = ManagedModelService.MatchVoiceDevices(native, llama, backend, device);
        return SpeechComputeDevice.Resolve(SpeechPack.QwenTts, "auto", devices)?.Key ?? "cpu";
    }

    public SpeechPackInfo Inspect(SpeechPack pack)
    {
        var model = _packages.Inspect(pack);
        return pack switch
        {
            SpeechPack.QwenAsr => model with { Supported = _models?.HasBundledRuntime ?? true },
            SpeechPack.QwenTts => VoiceInfo(model, SpeechVoiceRuntime.Inspect(),
                System.Runtime.Intrinsics.X86.Avx2.IsSupported),
            _ => model
        };
    }

    internal static SpeechPackInfo VoiceInfo(SpeechPackInfo model, SpeechPackInfo engine, bool avx2) =>
        new(model.Installed && engine.Installed, model.TotalBytes + (engine.Installed ? 0 : engine.TotalBytes),
            model.RemainingBytes + engine.RemainingBytes, avx2 && engine.Supported && model.Supported)
        {
            VoiceRuntimePending = !engine.Installed && engine.Supported,
            VoiceRuntimeBytes = engine.RemainingBytes
        };

    public async Task InstallAsync(SpeechPack pack, IProgress<double> progress, CancellationToken token)
    {
        if (!_installation.Wait(0)) throw new InvalidOperationException();
        Volatile.Write(ref _installing, (int)pack);
        var dictation = pack is SpeechPack.XAsr or SpeechPack.QwenAsr or SpeechPack.QwenAsrOnnx;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
        try
        {
            if (dictation) DictationStatusChanged?.Invoke(this, EventArgs.Empty);
            await Task.Run(() => PrepareAsync(pack, progress, cancel.Token), cancel.Token).ConfigureAwait(false);
        }
        finally
        {
            _usingHuggingFace = false;
            _installingVoiceRuntime = false;
            Volatile.Write(ref _installing, Idle);
            _installation.Release();
            if (dictation) DictationStatusChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private async Task PrepareAsync(SpeechPack pack, IProgress<double> progress, CancellationToken token)
    {
        var info = Inspect(pack);
        if (!info.Supported) throw new PlatformNotSupportedException();
        if (info.Installed) { progress.Report(1); return; }
        if (info.VoiceRuntimePending)
        {
            // Check the small, versioned engine before fetching large model weights.
            var modelReady = _packages.Installed(pack);
            var share = modelReady ? 1d : Math.Clamp(info.VoiceRuntimeBytes / (double)Math.Max(1, info.RemainingBytes), .01, .9);
            _installingVoiceRuntime = true;
            progress.Report(0);
            await SpeechVoiceRuntime.InstallAsync(new RangeProgress(progress, 0, share), token);
            if (!SpeechVoiceRuntime.Installed) throw new InvalidDataException();
            if (modelReady) return;
            _installingVoiceRuntime = false;
            progress = new RangeProgress(progress, share, 1);
        }
        await _packages.InstallAsync(pack, progress, token, mirror => _usingHuggingFace = mirror);
    }

    private sealed class RangeProgress(IProgress<double> progress, double start, double end) : IProgress<double>
    {
        public void Report(double value) => progress.Report(start + (end - start) * Math.Clamp(value, 0, 1));
    }

    public ValueTask DisposeAsync() => new(_shutdown.RunAsync(async () =>
    {
        await _lifetime.CancelAsync().ConfigureAwait(false);
        await _audio.WaitAsync().ConfigureAwait(false);
        _audio.Release();
        await _installation.WaitAsync().ConfigureAwait(false);
        _installation.Release();
        if (_ownsModels) await _models!.DisposeAsync().ConfigureAwait(false);
    }));

    public ISpeechSession Dictate()
    {
        var options = Options;
        return new SpeechSession(this, options.Dictation, options, "", "", phase =>
        {
            if (_activeDictation?.Phase == phase) return;
            _activeDictation = phase is { } value ? new(options.Dictation, value) : null;
            DictationStatusChanged?.Invoke(this, EventArgs.Empty);
        });
    }
    public ISpeechSession Speak(string text, string targetLanguage) =>
        new SpeechSession(this, Options.Reading, Options, text, targetLanguage);
    public ISpeechSession Preview(SpeechOptions options, bool english)
    {
        options = options.Normalize();
        return new SpeechSession(this, options.Reading, options,
            english ? "You can pick up your luggage near the exit." : "请收好随身物品，下一站是杭州东站。",
            english ? "en" : "zh");
    }

    internal CancellationToken Lifetime => _lifetime.Token;
    internal SemaphoreSlim Audio => _audio;
    internal Task WithDictationAsync(string choice, Func<LlamaAsrSession, string, CancellationToken, Task> use,
        CancellationToken token)
    {
        if (_models == null || !_packages.Installed(SpeechPack.QwenAsr)) throw new InvalidOperationException();
        return _models.WithDictationAsync(_settings(), choice, _packages.Folder(SpeechPack.QwenAsr), use, token);
    }
}

// The audio worker uses inherited pipes only. Never relay native errors to logs or error dialogs.
internal sealed class SpeechSession(SpeechProvider provider, SpeechPack pack, SpeechOptions settings,
    string text, string target, Action<SpeechPhase?>? dictationPhase = null) : ISpeechSession
{
    private readonly CancellationTokenSource _stop = new();
    private Stream? _commands;
    private bool _finishRequested;
    private readonly object _sync = new();
    private void Command(byte value)
    {
        lock (_sync)
        {
            if (value == 1) _finishRequested = true;
            try { _commands?.WriteByte(value); _commands?.Flush(); }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { _stop.Cancel(); }
        }
    }
    public void StopDictation() => Command(1);
    public void Pause(bool paused) => Command(paused ? (byte)2 : (byte)3);
    public void Dispose() => _stop.Cancel();

    public Task RunAsync(IProgress<SpeechProgress> progress, CancellationToken token) =>
        Task.Run(() => Run(progress, token), token);

    private async Task Run(IProgress<SpeechProgress> progress, CancellationToken token)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token, _stop.Token, provider.Lifetime);
        if (!await provider.Audio.WaitAsync(TimeSpan.FromSeconds(5), cancel.Token)) throw new InvalidOperationException();
        try
        {
            dictationPhase?.Invoke(SpeechPhase.Loading);
            if (pack == SpeechPack.QwenAsr)
            {
                progress.Report(new SpeechProgress(SpeechPhase.Loading));
                await provider.WithDictationAsync(settings.DictationDevice, async (asr, label, ct) =>
                {
                    lock (_sync)
                        if (_finishRequested) { progress.Report(new SpeechProgress(SpeechPhase.Finished)); return; }
                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    await RunWorker(progress, linked, "cpu", asr, label);
                }, cancel.Token);
                return;
            }
            var choice = pack is SpeechPack.XAsr or SpeechPack.QwenAsrOnnx ? settings.DictationDevice : settings.ReadingDevice;
            var automatic = SpeechComputeDevice.IsAutomatic(choice);
            if (automatic &&
                (!NativeSpeechCompute.Available(SpeechComputeDevice.BackendFor(pack)) ||
                (choice == "auto" && SpeechComputeDevice.PreferCpu(pack, Environment.ProcessorCount))))
                choice = "cpu";
            else if (pack == SpeechPack.QwenTts && choice == "auto")
                choice = await provider.AutomaticVoiceDeviceAsync(cancel.Token);
            try { await RunWorker(progress, cancel, choice); }
            catch (SpeechDeviceUnavailableException) when (automatic && choice != "cpu")
            {
                // A fresh process is necessary after a failed provider load. Never
                // reopen a microphone or repeat audio that may already have played.
                await RunWorker(progress, cancel, "cpu");
            }
        }
        finally
        {
            try { dictationPhase?.Invoke(null); }
            finally { provider.Audio.Release(); }
        }
    }

    internal static ProcessStartInfo WorkerStart(string command, string backend)
    {
        var info = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            WorkingDirectory = AppContext.BaseDirectory
        };
        if (Path.GetFileNameWithoutExtension(info.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            info.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "PingYi.App.dll"));
        info.ArgumentList.Add(command);
        if (backend == "vulkan")
        {
            // Avoid incorrect EOS prediction with the quantized talker on AMD.
            foreach (var feature in new[] { "COOPMAT", "F16", "GRAPH_OPTIMIZE", "INTEGER_DOT_PRODUCT", "MMVQ", "ASYNC" })
                info.Environment["GGML_VK_DISABLE_" + feature] = "1";
        }
        return info;
    }

    private async Task RunWorker(IProgress<SpeechProgress> progress, CancellationTokenSource cancel, string choice,
        LlamaAsrSession? asr = null, string? asrDevice = null)
    {
        var info = WorkerStart(SpeechWorker.Switch, choice == "cpu" ? "cpu" : SpeechComputeDevice.BackendFor(pack));
        cancel.Token.ThrowIfCancellationRequested();
        await using var child = OwnedProcessScope.Start(info);
        var p = child.Process;
        using var registration = cancel.Token.Register(() => _ = child.StopAsync());
        using var initializationTimeout = new CancellationTokenSource();
        using var timeoutRegistration = initializationTimeout.Token.Register(() => _ = child.StopAsync());
        if (choice != "cpu") initializationTimeout.CancelAfter(TimeSpan.FromSeconds(60));
        var discard = p.StandardError.BaseStream.CopyToAsync(Stream.Null);
        var initializing = choice != "cpu";
        var device = "CPU";
        try
        {
            using var writer = new BinaryWriter(p.StandardInput.BaseStream, Encoding.UTF8, true);
            writer.Write((int)pack);
            writer.Write(settings.Speaker);
            writer.Write(settings.Speed);
            writer.Write(choice);
            writer.Write(target);
            writer.Write(text);
            writer.Flush();
            lock (_sync)
            {
                _commands = writer.BaseStream;
                if (_finishRequested) { writer.Write((byte)1); writer.Flush(); }
            }
            using var reader = new BinaryReader(p.StandardOutput.BaseStream, Encoding.UTF8, true);
            var transcript = new StringBuilder();
            while (true)
            {
                var code = reader.ReadByte();
                if (code == SpeechAudioPipe.Segment && asr != null)
                {
                    var pcm = SpeechAudioPipe.Read(reader);
                    try { SpeechWorker.Append(transcript, await asr.TranscribeAsync(pcm, cancel.Token)); }
                    finally { Array.Clear(pcm); }
                    continue;
                }
                var state = (SpeechPhase)code;
                if (!Enum.IsDefined(state)) throw new InvalidDataException();
                var message = reader.ReadString();
                int seconds = reader.ReadInt32();
                if (state == SpeechPhase.Ready)
                {
                    initializing = false;
                    initializationTimeout.CancelAfter(Timeout.InfiniteTimeSpan);
                    continue;
                }
                if (state == SpeechPhase.Loading) { device = asrDevice ?? message; message = ""; }
                else initializing = false;
                if (asr != null && state is SpeechPhase.Listening or SpeechPhase.Finished)
                    message = transcript.ToString();
                var update = new SpeechProgress(state, message, seconds, device);
                cancel.Token.ThrowIfCancellationRequested();
                if (state is SpeechPhase.Listening or SpeechPhase.Recognizing) dictationPhase?.Invoke(state);
                progress.Report(update);
                if (state == SpeechPhase.Finished) break;
            }
            await p.WaitForExitAsync(cancel.Token);
            await discard;
            if (p.ExitCode != 0) throw new InvalidOperationException();
        }
        catch (Exception) when (cancel.IsCancellationRequested) { throw new OperationCanceledException(cancel.Token); }
        catch (IOException) when (initializing) { throw new SpeechDeviceUnavailableException(); }
        finally { lock (_sync) _commands = null; }
    }
}
