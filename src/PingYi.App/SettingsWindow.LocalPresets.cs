using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using PingYi.Core;
using static PingYi.App.CaptureUiText;

namespace PingYi.App;

public partial class SettingsWindow
{
    // The editor can contain an unverified model or GPU. Keep its choices separate
    // from the saved preferences and reuse only the matching hardware inventory.
    private ManagedMultimodalModel? _presetModel;
    private string _presetBackend = "auto", _presetDevice = "auto";
    private string? _presetDetectedBackend;
    private RuntimeDevice? _presetGpu;
    private IReadOnlyList<SpeechComputeDevice>? _speechDevices;
    private CancellationTokenSource? _speechDetection;

    private async Task DetectSpeechPresetsAsync()
    {
        if (_services == null || _settingsClosed) return;
        _speechDetection?.Cancel();
        using var request = _speechDetection = new CancellationTokenSource();
        try
        {
            var devices = await _services.Speech.DetectDevicesAsync(request.Token);
            if (!request.IsCancellationRequested && !_settingsClosed) _speechDevices = devices;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { return; }
        catch { _speechDevices = []; }
        finally { if (_speechDetection == request) _speechDetection = null; }
        if (!_settingsClosed) RefreshLocalPresets();
    }

    private void InitializeLocalPresets()
    {
        PresetValues.SizeChanged += (_, e) =>
        {
            var stack = e.NewSize.Width < 560;
            Grid.SetColumnSpan(TranslationPresets, stack ? 3 : 1);
            Grid.SetColumn(SpeechPresets, stack ? 0 : 2);
            Grid.SetColumnSpan(SpeechPresets, stack ? 3 : 1);
            Grid.SetRow(SpeechPresets, stack ? 1 : 0);
            PresetDivider.IsVisible = !stack;
            PresetValues.RowSpacing = stack ? 6 : 0;
        };
        RuntimeHardware.InventoryChanged += UpdatePresetInventory;
    }

    private void UpdatePresetInventory()
    {
        if (_settingsClosed || (RuntimeBackend.SelectedItem as ManagedRuntimeBackend)?.Id != _presetBackend)
            return;
        var backend = RuntimeHardware.DetectedBackend;
        if (backend == null && RuntimeHardware.SelectedDevice != _presetDevice) return;
        var devices = RuntimeHardware.DetectedDevices;
        _presetDetectedBackend = backend;
        _presetGpu = null;
        if (backend is not null and not "cpu")
        {
            try { _presetGpu = RuntimeDeviceChoice.Resolve(_presetDevice, backend, devices); }
            catch (ProviderException) { /* Retain the saved ID and mark it for confirmation. */ }
        }
        RefreshHardwarePresets();
    }

    private void SetLocalPresets(AppSettings saved)
    {
        _presetModel = ManagedMultimodalModels.TryGet(saved.ManagedModelPackageId, out var model) ? model : null;
        var backend = ManagedRuntimeBackends.Normalize(saved.ManagedRuntimeBackend);
        var device = backend == "cpu" ? "auto" : RuntimeDeviceChoice.Normalize(saved.ManagedRuntimeDevice);
        if (_presetBackend != backend || _presetDevice != device)
        {
            _presetBackend = backend;
            _presetDevice = device;
            _presetDetectedBackend = null;
            _presetGpu = null;
            UpdatePresetInventory();
            // Speech auto selection follows the saved translation backend and GPU.
            // Edits in the runtime panel must not change that preference.
            if (LocalSettingsTab.IsSelected)
            {
                _speechDevices = null;
                _ = DetectSpeechPresetsAsync();
            }
        }
        RefreshLocalPresets();
    }

    private void RefreshPresetLabels()
    {
        PresetHeading.Text = Pick("本地预设", "Local presets");
        PresetDraftLabel.Text = Pick("有未应用的选择", "Not applied");
        LocalSpeechOptionsButton.Content = Pick("语音设置  ›", "Voice settings  ›");
        PresetTranslationLabel.Text = Pick("翻译模型", "Translation");
        PresetRuntimeLabel.Text = Pick("运行后端", "Runtime");
        PresetGpuLabel.Text = Pick("执行显卡", "GPU");
        PresetDictationLabel.Text = Pick("听写模型", "Dictation");
        PresetReadingLabel.Text = Pick("朗读模型", "Read aloud");
        PresetDictationDeviceLabel.Text = Pick("听写设备", "ASR device");
        PresetReadingDeviceLabel.Text = Pick("朗读设备", "TTS device");
        PresetVoiceLabel.Text = Pick("音色与语速", "Voice & speed");
    }

    private void RefreshLocalPresets()
    {
        var model = _presetModel ?? ManagedMultimodalModels.Recommended;
        var name = LocalModelPicker.ShortName(model) + " · Q4";
        ShowValue(PresetTranslation, PresetTranslationLabel, name +
            (_presetModel == null ? Pick("（默认）", " (default)") : ""));
        PresetDraft.IsVisible = LocalModels.SelectedModel != model ||
            (RuntimeBackend.SelectedItem as ManagedRuntimeBackend)?.Id != _presetBackend ||
            RuntimeHardware.SelectedDevice != _presetDevice;
        RefreshHardwarePresets();

        var speech = _services?.Speech;
        var options = speech?.Options ?? new SpeechOptions();
        var dictationInfo = speech?.Inspect(options.Dictation);
        var readingInfo = speech?.Inspect(options.Reading);
        ShowValue(PresetDictation, PresetDictationLabel, SpeechPreset(options.Dictation, options.DictationEnabled, dictationInfo));
        ShowValue(PresetReading, PresetReadingLabel, SpeechPreset(options.Reading, options.ReadingEnabled, readingInfo));
        ShowValue(PresetDictationDevice, PresetDictationDeviceLabel,
            SpeechDevicePicker.Describe(options.Dictation, options.DictationDevice, speech == null ? [] : _speechDevices));
        ShowValue(PresetReadingDevice, PresetReadingDeviceLabel,
            SpeechDevicePicker.Describe(options.Reading, options.ReadingDevice, speech == null ? [] : _speechDevices,
                readingInfo?.VoiceRuntimePending == true));
        PresetDictationDevice.Opacity = options.DictationEnabled ? 1 : .65;
        PresetReadingDevice.Opacity = options.ReadingEnabled ? 1 : .65;
        var voice = options.Reading == SpeechPack.Melo ? Pick("中英女声", "ZH/EN female")
            : options.Speaker == "auto" ? Pick("按语言自动选择", "Match language") : options.Speaker;
        var rate = FormattableString.Invariant($"{options.Speed / 100d:0.0#}×");
        ShowValue(PresetVoice, PresetVoiceLabel, $"{voice} · {rate}");
        PresetVoice.Opacity = options.ReadingEnabled ? 1 : .65;

        string SpeechPreset(SpeechPack pack, bool enabled, SpeechPackInfo? status)
        {
            var label = SpeechPackText.Name(pack);
            if (!enabled) return label + Pick(" · 未启用", " · Off");
            if (speech == null || status is not { } info) return label + Pick(" · 默认", " · Default");
            if (!info.Supported) return label + Pick(" · 不支持", " · Unsupported");
            if (speech.InstallingPack == pack) return label + (speech.InstallingVoiceRuntime
                ? Pick(" · 安装引擎中", " · Installing engine") : Pick(" · 安装中", " · Installing"));
            if (info.Installed) return label + Pick(" · 已安装", " · Installed");
            if (info.VoiceRuntimePending && info.RemainingBytes == info.VoiceRuntimeBytes)
                return label + Pick(" · 待安装引擎", " · Engine needed");
            if (info.RemainingBytes == 0) return label + Pick(" · 待安装", " · Pending");
            return label + (info.RemainingBytes < info.TotalBytes
                ? Pick(" · 可续传", " · Resume") : Pick(" · 未下载", " · Not installed"));
        }
    }

    private void RefreshHardwarePresets()
    {
        var automatic = Pick("自动", "Auto");
        var backend = ManagedRuntimeBackends.Get(_presetBackend).LocalizedDisplayName;
        if (_presetBackend == "auto" && _presetDetectedBackend is { } detected)
        {
            var candidate = detected switch
            {
                "vulkan" => "Vulkan", "cpu" => "CPU", "cuda12" => "CUDA 12", "cuda13" => "CUDA 13",
                "rocm" => "ROCm", _ => ManagedRuntimeBackends.Get(detected).LocalizedDisplayName
            };
            backend = $"{automatic} · {candidate}";
        }
        ShowValue(PresetRuntime, PresetRuntimeLabel, backend);

        string gpu;
        if (_presetBackend == "cpu") gpu = Pick("不使用显卡", "No GPU");
        else if (_presetGpu is { } device)
            gpu = _presetDevice == "auto" ? $"{automatic} · {device.Name}" : $"{device.Name} · {device.Id}";
        else if (RuntimeDeviceChoice.TryParse(_presetDevice, out _, out var id, out _))
            gpu = id + Pick(" · 待确认", " · Check device");
        else gpu = _presetDetectedBackend == "cpu"
            ? Pick("自动 · 仅 CPU", "Auto · CPU only") : Pick("自动选择", "Automatic");
        ShowValue(PresetGpu, PresetGpuLabel, gpu);
        var tip = _presetGpu == null ? null : (_presetDevice == "auto"
            ? Pick("自动选择候选设备", "Automatic candidate") : Pick("已指定设备", "Saved device"))
            + $" · {_presetGpu.Name} · {_presetGpu.TotalMiB / 1024d:0.#} GiB · {_presetGpu.Id}";
        if (!Equals(ToolTip.GetTip(PresetGpu), tip)) ToolTip.SetTip(PresetGpu, tip);
    }

    private static void ShowValue(TextBlock value, TextBlock label, string text)
    {
        if (value.Text != text) value.Text = text;
        AutomationProperties.SetName(value, $"{label.Text} · {text}");
    }
}
