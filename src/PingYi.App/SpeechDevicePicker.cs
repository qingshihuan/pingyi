using Avalonia.Automation;
using Avalonia.Controls;
using PingYi.Core;
using static PingYi.App.CaptureUiText;

namespace PingYi.App;

internal sealed class SpeechDevicePicker
{
    private sealed record Item(string Key, string Text)
    {
        public override string ToString() => Text;
    }

    private readonly ComboBox _dictation, _reading;
    private readonly CancellationTokenSource _closed = new();
    private readonly ISpeechProvider _speech;
    private readonly Dictionary<SpeechPack, string> _choices = [];
    private Task _detection = Task.CompletedTask;
    private SpeechPack _asr, _tts;
    private IReadOnlyList<SpeechComputeDevice>? _devices;
    private bool _binding;
    public bool Detecting { get; private set; }
    public string Dictation => Selected(_dictation);
    public string Reading => Selected(_reading);
    public event Action? Changed;
    private static string Selected(ComboBox combo) => (combo.SelectedItem as Item)?.Key ?? "auto";

    public SpeechDevicePicker(ISpeechProvider speech, ComboBox dictation, ComboBox reading, Window window)
    {
        _speech = speech;
        _dictation = dictation;
        _reading = reading;
        var options = speech.Options;
        _asr = options.Dictation;
        _tts = options.Reading;
        AutomationProperties.SetName(_dictation, Pick("听写运行设备", "Dictation device"));
        AutomationProperties.SetName(_reading, Pick("朗读运行设备", "Read-aloud device"));
        _dictation.SelectionChanged += (_, _) => SelectionChanged(_dictation);
        _reading.SelectionChanged += (_, _) => SelectionChanged(_reading);
        Bind(options.DictationDevice, options.ReadingDevice);
        window.Opened += async (_, _) => await DetectAsync();
        window.Closed += (_, _) => _closed.Cancel();
    }

    private void SelectionChanged(ComboBox combo)
    {
        ToolTip.SetTip(combo, combo.SelectedItem?.ToString());
        if (!_binding) Changed?.Invoke();
    }

    public void SetModels(SpeechPack asr, SpeechPack tts)
    {
        if (_asr == asr && _tts == tts) return;
        _choices[_asr] = Dictation;
        _choices[_tts] = Reading;
        _asr = asr;
        _tts = tts;
        Bind(_choices.GetValueOrDefault(asr, "auto"), _choices.GetValueOrDefault(tts, "auto"));
    }

    public Task DetectAsync()
    {
        if (!Detecting) _detection = DetectCoreAsync();
        return _detection;
    }

    // An inventory started before the runtime was installed cannot include
    // its native Vulkan devices. Wait for it, then explicitly probe again.
    public async Task RefreshAfterInstallAsync()
    {
        await _detection;
        await DetectAsync();
    }

    private async Task DetectCoreAsync()
    {
        if (_closed.IsCancellationRequested) return;
        Detecting = true;
        Changed?.Invoke();
        try { _devices = await _speech.DetectDevicesAsync(_closed.Token); }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested) { return; }
        catch { _devices = []; }
        finally { Detecting = false; }
        if (_closed.IsCancellationRequested) return;
        Bind(Dictation, Reading);
        Changed?.Invoke();
    }

    public bool Missing(bool dictation) => _devices != null && (dictation
        ? Missing(_asr, Dictation, _devices)
        : !RuntimePending(_tts) && Missing(_tts, Reading, _devices));

    private bool RuntimePending(SpeechPack pack) =>
        pack == SpeechPack.QwenTts && _speech.Inspect(pack).VoiceRuntimePending;

    private static bool Missing(SpeechPack pack, string key, IReadOnlyList<SpeechComputeDevice> inventory) =>
        !SpeechComputeDevice.IsAutomatic(key) && key != "cpu" &&
        !SpeechComputeDevice.Compatible(pack, inventory).Any(d => d.Key == key);

    public static string Describe(SpeechPack pack, string key, IReadOnlyList<SpeechComputeDevice>? inventory,
        bool runtimePending = false)
    {
        if (key == "cpu") return "CPU";
        var mode = key switch
        {
            "auto" => Pick("自动选择", "Auto"),
            "gpu" => Pick("优先显卡", "Prefer GPU"),
            _ when RuntimeDeviceChoice.TryParse(key, out var backend, out var id, out _) =>
                backend switch { "cuda12" => "CUDA 12 · " + id, "cuda13" => "CUDA 13 · " + id,
                    "rocm" => "ROCm · " + id, _ => id },
            _ => SpeechComputeDevice.BackendFor(pack) == "directml" ? "DirectML" : "Vulkan"
        };
        if (runtimePending) return mode + Pick(" · 安装后检测", " · Detect after install");
        if (inventory == null) return mode + Pick(" · 检测中…", " · Detecting…");
        if (Missing(pack, key, inventory)) return mode + Pick(" · 已选显卡不可用", " · GPU unavailable");
        var device = SpeechComputeDevice.Resolve(pack, key, inventory);
        if (device == null) return mode + " · CPU";
        return SpeechComputeDevice.IsAutomatic(key) ? $"{mode} · {device.Label}" : device.Label;
    }

    private void Bind(string dictation, string reading)
    {
        _binding = true;
        try
        {
            Populate(_dictation, _asr, dictation);
            Populate(_reading, _tts, reading);
        }
        finally { _binding = false; }
    }

    private void Populate(ComboBox combo, SpeechPack pack, string key)
    {
        var pending = RuntimePending(pack);
        var devices = pending ? [] : SpeechComputeDevice.Compatible(pack, _devices ?? []).ToArray();
        var items = new List<Item> { new("auto", Describe(pack, "auto", _devices, pending)) };
        if (pending || devices.Length > 0 || key == "gpu") items.Add(new("gpu", Describe(pack, "gpu", _devices, pending)));
        items.Add(new("cpu", Pick("仅 CPU", "CPU only")));
        foreach (var gpu in devices)
        {
            var memory = gpu.Shared ? Pick("共享显存", "Shared") : $"{gpu.TotalMiB / 1024d:0.#} GiB";
            items.Add(new(gpu.Key, $"{gpu.Label} · {memory}"));
        }
        if (!items.Any(i => i.Key == key)) items.Add(new(key, Describe(pack, key, _devices, pending)));
        combo.ItemsSource = items;
        combo.SelectedIndex = items.FindIndex(i => i.Key == key);
    }
}
