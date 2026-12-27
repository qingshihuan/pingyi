using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PingYi.Core;
using PingYi.Infrastructure;
using Xunit;

namespace PingYi.App.Tests;

public sealed class FirstRunSpeechTests
{
    private static readonly SpeechHardware Light = new(4, 2900, true, TranslationLoad.Cpu);
    private static readonly SpeechHardware Fast = new(16, 17408, true, TranslationLoad.DedicatedGpu);

    private sealed class FakeSpeech : ISpeechProvider
    {
        public SpeechOptions Options { get; set; } = new();
        public bool HasSavedOptions { get; set; }
        public bool Busy => false;
        public event EventHandler? DictationStatusChanged { add { } remove { } }
        public SpeechPack? InstallingPack { get; set; }
        public bool InstallingVoiceRuntime { get; set; }
        public bool UsingHuggingFace { get; set; }
        public bool RuntimePending { get; set; }
        public long RuntimeBytes { get; set; }
        public SpeechPack? Unsupported { get; set; }
        public SpeechComputeDevice? VoiceGpuAfterInstall { get; set; }
        public DictationActivity? ActiveDictation { get; set; }
        public HashSet<SpeechPack> InstalledPacks { get; } = [];
        public List<SpeechPack> Downloads { get; } = [];
        public int Saves;
        public SpeechPack? Failure;
        public bool Stall;
        public bool Cancelled;
        public IReadOnlyList<SpeechComputeDevice> Devices = [];
        public int Probes;
        public Task<IReadOnlyList<SpeechComputeDevice>> DetectDevicesAsync(CancellationToken token)
        {
            Probes++;
            return Task.FromResult(Devices);
        }
        public bool Installed(SpeechPack pack) => InstalledPacks.Contains(pack) && !(RuntimePending && pack == SpeechPack.QwenTts);
        public SpeechPackInfo Inspect(SpeechPack pack)
        {
            var size = SpeechPackage.Get(pack).Assets.Sum(a => a.Size);
            var pending = RuntimePending && pack == SpeechPack.QwenTts;
            var bytes = pending ? RuntimeBytes : 0;
            return new(Installed(pack), size + bytes, (InstalledPacks.Contains(pack) ? 0 : size) + bytes, Unsupported != pack)
            { VoiceRuntimePending = pending, VoiceRuntimeBytes = bytes };
        }
        public async Task InstallAsync(SpeechPack pack, IProgress<double> progress, CancellationToken token)
        {
            Downloads.Add(pack);
            progress.Report(.42);
            if (Stall)
            {
                try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
                catch (OperationCanceledException) { Cancelled = true; throw; }
            }
            if (Failure == pack) throw new IOException("Synthetic download failure");
            if (pack == SpeechPack.QwenTts && RuntimePending)
            {
                RuntimePending = false;
                if (VoiceGpuAfterInstall is { } card) Devices = [.. Devices, card];
            }
            InstalledPacks.Add(pack);
        }

        public void Save(SpeechOptions options) { Saves++; Options = options; }
        public ISpeechSession Dictate() => throw new InvalidOperationException();
        public ISpeechSession Speak(string text, string targetLanguage) => throw new InvalidOperationException();
        public ISpeechSession Preview(SpeechOptions options, bool english) => throw new InvalidOperationException();
    }

    [Fact]
    public void Dictation_does_not_mistake_tts_downloads_for_dictation_and_exposes_no_transcripts()
    {
        var service = new FakeSpeech { InstallingPack = SpeechPack.Melo };
        service.InstalledPacks.Add(SpeechPack.Melo);
        Assert.Equal("dictation-missing", DictationStatus.Inspect(service).Readiness.Reason);
        service.InstallingPack = SpeechPack.QwenAsr;
        Assert.Equal("dictation-installing", DictationStatus.Inspect(service).Readiness.Reason);
        Assert.Equal(SpeechPack.QwenAsr, DictationStatus.Inspect(service).Pack);
        service.InstallingPack = SpeechPack.QwenAsrOnnx;
        Assert.Equal("dictation-installing", DictationStatus.Inspect(service).Readiness.Reason);
        service.InstallingPack = null;
        foreach (var (phase, reason) in new[] { (SpeechPhase.Loading, "dictation-loading"),
            (SpeechPhase.Listening, "dictation-listening"), (SpeechPhase.Recognizing, "dictation-recognizing") })
        {
            service.ActiveDictation = new(SpeechPack.XAsr, phase);
            var status = DictationStatus.Inspect(service);
            Assert.Equal(ModeReadinessState.InProgress, status.Readiness.State);
            Assert.Equal(reason, status.Readiness.Reason);
        }
        service.ActiveDictation = null;
        service.InstalledPacks.Add(SpeechPack.XAsr);
        Assert.True(DictationStatus.Inspect(service).Readiness.IsReady);
    }

    private static void Click(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static void Within(Window owner, Control child)
    {
        Assert.True(child.IsEffectivelyVisible && child.IsEffectivelyEnabled);
        var point = child.TranslatePoint(default, owner)!.Value;
        Assert.InRange(point.Y, 0, owner.ClientSize.Height - child.Bounds.Height + 1);
        Assert.InRange(point.X, 0, owner.ClientSize.Width - child.Bounds.Width + 1);
        Assert.True(child.Bounds.Height > 0 && child.Bounds.Width > 0);
    }

    private static void Render(Window view, string name)
    {
        Dispatcher.UIThread.RunJobs();
        view.UpdateLayout();
        var directory = Environment.GetEnvironmentVariable("PINGYI_UI_ARTIFACTS");
        if (string.IsNullOrWhiteSpace(directory)) return;
        Directory.CreateDirectory(directory);
        using var frame = view.CaptureRenderedFrame();
        Assert.NotNull(frame);
        frame.Save(Path.Combine(directory, name + ".png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }

    [AvaloniaTheory]
    [InlineData("zh-CN", 576, 465, false)]
    [InlineData("en-US", 440, 360, true)]
    [InlineData("zh-CN", 440, 360, false)]
    [InlineData("zh-CN", 576, 465, true)]
    [InlineData("en-US", 576, 465, false)]
    public async Task Skip_stays_available_during_install_and_does_not_change_preferences(
        string language, int width, int height, bool dark)
    {
        UiText.Configure(language);
        var speech = new FakeSpeech { Stall = true };
        var window = new FirstRunSpeechWindow(speech, Light)
        {
            Width = width, Height = height, RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light
        };
        var owner = new Window();
        try
        {
            owner.Show();
            var shown = window.ShowDialog(owner);
            var name = $"speech-setup-{language}-{width}" + (dark ? "-dark" : "");
            Render(window, name);
            var skip = window.FindControl<Button>("SkipButton")!;
            var apply = window.FindControl<Button>("ApplyButton")!;
            Within(window, skip);
            Within(window, apply);
            Assert.Contains("287 MiB", apply.Content!.ToString()!);
            Assert.Empty(speech.Downloads);
            if (height == 465)
                Assert.True(window.FindControl<ScrollViewer>("OptionsScroll")!.ScrollBarMaximum.Y < 1);
            Click(apply);
            Render(window, name + "-busy");
            Assert.False(apply.IsEnabled);
            Within(window, skip);
            Assert.True(window.FindControl<ProgressBar>("InstallProgress")!.IsVisible);
            Click(apply);
            Click(skip);
            await shown;
            await window.OperationTask;
            Assert.True(speech.Cancelled);
            Assert.Equal([SpeechPack.XAsr], speech.Downloads);
            Assert.Equal(0, speech.Saves);
        }
        finally { window.Close(); owner.Close(); }
    }

    [AvaloniaFact]
    public void Recommendation_respects_saved_choices_and_escape_skips_without_installing()
    {
        UiText.Configure("zh-CN");
        var speech = new FakeSpeech { HasSavedOptions = true };
        var window = new FirstRunSpeechWindow(speech, Fast);
        try
        {
            window.Show();
            Render(window, "speech-setup-saved");
            var apply = window.FindControl<Button>("ApplyButton")!;
            Assert.Contains("287 MiB", apply.Content!.ToString()!);
            Click(window.FindControl<Button>("ApplyRecommendation")!);
            Render(window, "speech-setup-fast");
            var remaining = speech.Inspect(SpeechPack.QwenAsr).RemainingBytes + speech.Inspect(SpeechPack.QwenTts).RemainingBytes;
            Assert.Contains(SpeechPackText.Size(remaining), apply.Content!.ToString()!);
            window.KeyPress(Key.Escape, RawInputModifiers.None, default, null);
            Assert.False(window.IsVisible);
            Assert.Empty(speech.Downloads);
            Assert.Equal(0, speech.Saves);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task Only_opted_in_models_are_downloaded_and_voice_and_speed_are_preserved(bool listen, bool speak)
    {
        UiText.Configure("zh-CN");
        var speech = new FakeSpeech { Options = new(Speaker: "Serena", Speed: 125), HasSavedOptions = true };
        var window = new FirstRunSpeechWindow(speech, Fast);
        try
        {
            window.Show();
            window.FindControl<ToggleButton>("EnableDictation")!.IsChecked = listen;
            window.FindControl<ToggleButton>("EnableReading")!.IsChecked = speak;
            var auto = window.FindControl<CheckBox>("AutoReadTranslation")!;
            Assert.True(auto.IsChecked);
            Assert.Equal(speak, auto.IsEnabled);
            if (speak) auto.IsChecked = false;
            var apply = window.FindControl<Button>("ApplyButton")!;
            var expected = listen ? "128 MiB" : speak ? "159 MiB" : "保存并开始使用";
            Assert.Contains(expected, apply.Content!.ToString()!);
            Assert.Empty(speech.Downloads);
            Click(apply);
            await window.OperationTask;
            Assert.Equal(1, speech.Saves);
            Assert.Equal(listen, speech.Options.DictationEnabled);
            Assert.Equal(speak, speech.Options.ReadingEnabled);
            Assert.Equal(!speak, speech.Options.AutoReadTranslation);
            Assert.Equal("Serena", speech.Options.Speaker);
            Assert.Equal(125, speech.Options.Speed);
            Assert.Equal(SpeechSetup.Selected(speech.Options), speech.Downloads);
            Assert.False(window.IsVisible);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Retry_only_downloads_missing_pack_and_persists_after_both_pass()
    {
        UiText.Configure("zh-CN");
        var speech = new FakeSpeech { Failure = SpeechPack.Melo };
        var window = new FirstRunSpeechWindow(speech, Light);
        try
        {
            window.Show();
            var apply = window.FindControl<Button>("ApplyButton")!;
            Click(apply);
            await window.OperationTask;
            Render(window, "speech-setup-retry");
            Assert.True(window.IsVisible);
            Assert.Equal(0, speech.Saves);
            Within(window, window.FindControl<Button>("SkipButton")!);
            Assert.Contains("失败", window.FindControl<TextBlock>("Hint")!.Text);
            Assert.Contains("159 MiB", apply.Content!.ToString()!);
            speech.Failure = null;
            Click(apply);
            await window.OperationTask;
            Assert.Equal([SpeechPack.XAsr, SpeechPack.Melo, SpeechPack.Melo], speech.Downloads);
            Assert.Equal(1, speech.Saves);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Downloaded_parts_install_offline_and_are_reused_when_test_packs_are_provided()
    {
        if (Environment.GetEnvironmentVariable("PINGYI_SETUP_TEST_SPEECH") is not { Length: > 0 } source) return;
        UiText.Configure("zh-CN");
        var root = Directory.CreateTempSubdirectory("pingyi-voice-install-");
        try
        {
            var provider = new SpeechProvider(root.FullName, root.FullName);
            var packages = new SpeechPackages(root.CreateSubdirectory("speech").FullName);
            foreach (var pack in new[] { SpeechPack.XAsr, SpeechPack.Melo })
            {
                var asset = Assert.Single(SpeechPackage.Get(pack).Assets);
                var name = pack == SpeechPack.XAsr ? "x.tar.bz2" : Path.GetFileName(asset.Url);
                var archive = Path.Combine(source, name);
                Assert.Equal(asset.Size, new FileInfo(archive).Length);
                File.Copy(archive, packages.Folder(pack) + "." + asset.Hash[..12] + ".part");
            }
            var window = new FirstRunSpeechWindow(provider, Light);
            try
            {
                window.Show();
                var apply = window.FindControl<Button>("ApplyButton")!;
                Assert.Equal("校验并启用", apply.Content);
                Click(apply);
                await window.OperationTask.WaitAsync(TimeSpan.FromMinutes(3));
                Assert.False(window.IsVisible);
                Assert.True(provider.HasSavedOptions);
                Assert.True(provider.Installed(SpeechPack.XAsr));
                Assert.True(provider.Installed(SpeechPack.Melo));
            }
            finally { window.Close(); }
            var reopened = new FirstRunSpeechWindow(new SpeechProvider(root.FullName, root.FullName), Fast);
            try
            {
                reopened.Show();
                Render(reopened, "speech-setup-installed");
                Assert.Equal("保存并开始使用", reopened.FindControl<Button>("ApplyButton")!.Content);
            }
            finally { reopened.Close(); }
        }
        finally { root.Delete(true); }
    }

    [AvaloniaFact]
    public void Voice_settings_probe_filter_refresh_and_save_separate_processors()
    {
        UiText.Configure("zh-CN");
        var dml = new SpeechComputeDevice("directml", 0, "AMD Radeon RX 6650 XT", 8192, 6800, false, "07:00.0");
        var vk = new SpeechComputeDevice("vulkan", 1, "AMD Radeon RX 7900 XT", 20480, 16000, false, "03:00.0");
        var speech = new FakeSpeech { Devices = [dml, vk] };
        var window = new SpeechOptionsWindow(speech);
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            T Find<T>(string name) where T : Control => window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
            var asr = Find<ComboBox>("DictationDevice");
            var tts = Find<ComboBox>("ReadingDevice");
            var model = Find<ComboBox>("ReadingModel");
            var save = Find<Button>("SaveSpeechOptions");
            Assert.Equal(1, speech.Probes);
            Assert.Equal(4, asr.ItemCount);
            Assert.Contains("DirectML", tts.Items[3]!.ToString());
            asr.SelectedIndex = 3;
            model.SelectedIndex = 1;
            Assert.Contains("Vulkan", tts.Items[3]!.ToString());
            tts.SelectedIndex = 3;
            model.SelectedIndex = 0;
            Assert.Equal(0, tts.SelectedIndex);
            model.SelectedIndex = 1;
            Assert.Equal(3, tts.SelectedIndex);
            Render(window, "speech-device-settings");
            Assert.True(window.GetVisualDescendants().OfType<ScrollViewer>().First().ScrollBarMaximum.Y < 1);
            speech.Devices = [vk];
            Click(Find<Button>("DetectSpeechDevices"));
            Assert.Equal(2, speech.Probes);
            Assert.Contains("不可用", asr.SelectedItem!.ToString());
            Assert.False(save.IsEnabled);
            Assert.Equal(0, speech.Saves);
            speech.Devices = [vk, dml with { Index = 2 }];
            Click(Find<Button>("DetectSpeechDevices"));
            Assert.True(save.IsEnabled);
            Assert.Contains("DirectML 2", asr.SelectedItem!.ToString());
            Click(save);
            Assert.Equal(dml.Key, speech.Options.DictationDevice);
            Assert.Equal(vk.Key, speech.Options.ReadingDevice);
            Assert.Empty(speech.Downloads);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Gguf_auto_device_label_respects_translation_selection_and_low_vram()
    {
        UiText.Configure("en-US");
        RuntimeDevice[] inventory = [
            new("vulkan", "Vulkan0", "AMD RX 6650 XT", 8192, 6000),
            new("vulkan", "Vulkan1", "AMD RX 7900 XT", 20480, 15000)
        ];
        var first = SpeechComputeDevice.FromRuntime(inventory[0], inventory) with { TranslationDevice = true };
        var second = SpeechComputeDevice.FromRuntime(inventory[1], inventory);
        string Current(params SpeechComputeDevice[] devices) => SpeechDevicePicker.Describe(SpeechPack.QwenAsr, "auto", devices);
        Assert.Contains(first.Name, Current(first, second));
        Assert.Contains(second.Name, Current(first with { FreeMiB = 900 }, second));
        Assert.Contains("CPU", Current(first with { FreeMiB = 900 }));
        Assert.Contains("CPU", Current(first with { TranslationOnCpu = true }, second));
        Assert.Contains(second.Name, SpeechDevicePicker.Describe(SpeechPack.QwenAsr, second.Key,
            [first with { TranslationOnCpu = true }, second]));
    }

    [AvaloniaFact]
    public void Gguf_uses_translation_devices_and_preserves_pins_per_model()
    {
        UiText.Configure("zh-CN");
        var dml = new SpeechComputeDevice("directml", 0, "AMD Radeon RX 6650 XT", 8192, 6800, false, "07:00.0");
        var gpu = new RuntimeDevice("vulkan", "Vulkan1", "AMD Radeon RX 7900 XT", 20480, 16000);
        var cuda = new RuntimeDevice("cuda12", "CUDA0", "NVIDIA RTX", 8192, 6000);
        var llamaGpu = SpeechComputeDevice.FromRuntime(gpu, [gpu]);
        var llamaCuda = SpeechComputeDevice.FromRuntime(cuda, [cuda]);
        var native = dml with { Backend = "vulkan" };
        var speech = new FakeSpeech { Devices = [dml, native, llamaGpu, llamaCuda] };
        speech.InstalledPacks.Add(SpeechPack.QwenAsrOnnx);
        var window = new SpeechOptionsWindow(speech);
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            T Find<T>(string name) where T : Control => window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
            var model = Find<ComboBox>("DictationModel");
            var devices = Find<ComboBox>("DictationDevice");
            Assert.Equal(3, model.ItemCount);
            Assert.Contains("GGUF", model.Items[1]!.ToString());
            Assert.Contains("ONNX", model.Items[2]!.ToString());
            devices.SelectedIndex = 3;
            model.SelectedIndex = 1;
            Assert.Contains("llama.cpp", Find<TextBlock>("SpeechOptionsStatus").Text);
            Assert.Equal(5, devices.ItemCount);
            Assert.Equal(0, devices.SelectedIndex);
            Assert.DoesNotContain(devices.Items, x => x!.ToString()!.Contains(dml.Name));
            devices.SelectedItem = devices.Items.Single(x => x!.ToString()!.StartsWith(llamaCuda.Label, StringComparison.Ordinal));
            model.SelectedIndex = 2;
            Assert.Equal(0, devices.SelectedIndex);
            Assert.Contains("DirectML", devices.Items[3]!.ToString());
            devices.SelectedIndex = 2;
            model.SelectedIndex = 0;
            Assert.Equal(3, devices.SelectedIndex);
            model.SelectedIndex = 2;
            Assert.Equal(2, devices.SelectedIndex);
            model.SelectedIndex = 1;
            Assert.Contains("CUDA", devices.SelectedItem!.ToString());
            Render(window, "speech-shared-llama");
            speech.Devices = [dml, native, llamaGpu];
            Click(Find<Button>("DetectSpeechDevices"));
            Assert.Contains("CUDA", devices.SelectedItem!.ToString());
            Assert.Contains("不可用", devices.SelectedItem!.ToString());
            Assert.False(Find<Button>("SaveSpeechOptions").IsEnabled);
            devices.SelectedItem = devices.Items.Single(x => x!.ToString()!.StartsWith(llamaGpu.Label, StringComparison.Ordinal));
            Click(Find<Button>("SaveSpeechOptions"));
            Assert.Equal(SpeechPack.QwenAsr, speech.Options.Dictation);
            Assert.Equal(RuntimeDeviceChoice.Encode(gpu, [gpu]), speech.Options.DictationDevice);
            Assert.Empty(speech.Downloads);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Unavailable_llama_runtime_explains_how_to_enable_gguf_without_downloading_weights()
    {
        UiText.Configure("zh-CN");
        var speech = new FakeSpeech { Unsupported = SpeechPack.QwenAsr };
        var window = new FirstRunSpeechWindow(speech, Fast) { Width = 440, Height = 360 };
        try
        {
            window.Show();
            var combo = window.FindControl<ComboBox>("DictationPack")!;
            Assert.Equal(2, combo.ItemCount);
            Assert.Equal(0, combo.SelectedIndex);
            combo.SelectedIndex = 1;
            Render(window, "speech-llama-missing");
            Assert.False(window.FindControl<Button>("ApplyButton")!.IsEnabled);
            Assert.Contains("llama.cpp", window.FindControl<TextBlock>("Hint")!.Text);
            Within(window, window.FindControl<Button>("SkipButton")!);
            Assert.Empty(speech.Downloads);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Legacy_onnx_is_available_only_for_existing_users_and_reuses_saved_device()
    {
        UiText.Configure("en-US");
        var dml = new SpeechComputeDevice("directml", 2, "NVIDIA RTX", 8192, 6000, false, "02:00.0");
        var speech = new FakeSpeech { Devices = [dml] };
        Assert.Equal([SpeechPack.XAsr, SpeechPack.QwenAsr], SpeechPackText.DictationPacks(speech));
        speech.HasSavedOptions = true;
        speech.Options = new SpeechOptions(SpeechPack.QwenAsrOnnx) { DictationDevice = dml.Key, ReadingEnabled = false };
        Assert.Equal(SpeechPack.QwenAsrOnnx, SpeechPackText.DictationPacks(speech)[2]);
        speech.InstalledPacks.Add(SpeechPack.QwenAsrOnnx);
        var window = new FirstRunSpeechWindow(speech, Fast);
        try
        {
            window.Show();
            var model = window.FindControl<ComboBox>("DictationPack")!;
            var devices = window.FindControl<ComboBox>("DictationDevice")!;
            Assert.Equal(2, model.SelectedIndex);
            Assert.Contains("Legacy", model.SelectedItem!.ToString());
            Assert.Contains("DirectML", devices.SelectedItem!.ToString());
            model.SelectedIndex = 1;
            Assert.Contains("llama.cpp", model.SelectedItem!.ToString());
            Assert.Equal(0, devices.SelectedIndex);
            model.SelectedIndex = 2;
            Click(window.FindControl<Button>("ApplyButton")!);
            await window.OperationTask;
            Assert.Equal(SpeechPack.QwenAsrOnnx, speech.Options.Dictation);
            Assert.Equal(dml.Key, speech.Options.DictationDevice);
            Assert.Empty(speech.Downloads);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("zh-CN", true)]
    [InlineData("en-US", false)]
    public async Task Pending_voice_runtime_can_install_before_confirming_a_saved_gpu(string language, bool gpuAvailable)
    {
        UiText.Configure(language);
        var card = new SpeechComputeDevice("vulkan", 1, "AMD RX 7900 XT", 20480, 16800, false, "03:00.0");
        var speech = new FakeSpeech
        {
            RuntimePending = true, RuntimeBytes = 21L << 20, HasSavedOptions = true,
            Options = new SpeechOptions(Reading: SpeechPack.QwenTts) { ReadingDevice = card.Key, DictationEnabled = false },
            VoiceGpuAfterInstall = gpuAvailable ? card : null
        };
        speech.InstalledPacks.Add(SpeechPack.QwenTts);
        var window = new FirstRunSpeechWindow(speech, Fast) { Width = 440, Height = 360 };
        try
        {
            window.Show();
            Render(window, "speech-voice-runtime-" + language);
            var apply = window.FindControl<Button>("ApplyButton")!;
            var devices = window.FindControl<ComboBox>("ReadingDevice")!;
            Assert.Contains("21 MiB", apply.Content!.ToString()!);
            Assert.Contains("GitHub", window.FindControl<TextBlock>("Hint")!.Text);
            Within(window, window.FindControl<Button>("SkipButton")!);
            Within(window, apply);
            Assert.Contains("Vulkan", devices.SelectedItem!.ToString());
            Assert.Equal(4, devices.ItemCount);
            Assert.Empty(speech.Downloads);
            Click(apply);
            await window.OperationTask;
            Assert.Equal([SpeechPack.QwenTts], speech.Downloads);
            Assert.Equal(2, speech.Probes);
            Assert.Equal(gpuAvailable ? 1 : 0, speech.Saves);
            Assert.Equal(!gpuAvailable, window.IsVisible);
            if (!gpuAvailable)
            {
                Assert.False(apply.IsEnabled);
                Assert.Contains("unavailable", devices.SelectedItem!.ToString());
                Within(window, window.FindControl<Button>("SkipButton")!);
                devices.SelectedIndex = 0;
                Click(apply);
                await window.OperationTask;
                Assert.Single(speech.Downloads);
                Assert.Equal("auto", speech.Options.ReadingDevice);
            }
            else Assert.Equal(card.Key, speech.Options.ReadingDevice);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Temporarily_unavailable_voice_is_preserved_when_saving_unrelated_dictation_changes()
    {
        UiText.Configure("zh-CN");
        var speech = new FakeSpeech
        {
            Unsupported = SpeechPack.QwenTts, HasSavedOptions = true,
            Options = new SpeechOptions(Reading: SpeechPack.QwenTts, Speaker: "Aiden", Speed: 125)
        };
        var window = new SpeechOptionsWindow(speech);
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            T Find<T>(string name) where T : Control => window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
            Assert.Equal(1, Find<ComboBox>("ReadingModel").SelectedIndex);
            Assert.False(Find<Button>("InstallReadingModel").IsEnabled);
            Assert.False(Find<Button>("PreviewSpeechButton").IsEnabled);
            Find<ComboBox>("DictationModel").SelectedIndex = 1;
            Assert.True(Find<Button>("SaveSpeechOptions").IsEnabled);
            Click(Find<Button>("SaveSpeechOptions"));
            Assert.Equal(new SpeechOptions(SpeechPack.QwenAsr, SpeechPack.QwenTts, "Aiden", 125), speech.Options);
            Assert.Empty(speech.Downloads);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Selecting_voice_installs_nothing_until_requested_then_refreshes_the_native_gpu_list()
    {
        UiText.Configure("en-US");
        var speech = new FakeSpeech
        {
            RuntimePending = true, RuntimeBytes = 0,
            VoiceGpuAfterInstall = new("vulkan", 0, "AMD RX 6650 XT", 8192, 6200, false, "07:00.0")
        };
        speech.InstalledPacks.Add(SpeechPack.QwenTts);
        var window = new SpeechOptionsWindow(speech);
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            T Find<T>(string name) where T : Control => window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
            var devices = Find<ComboBox>("ReadingDevice");
            Find<ComboBox>("ReadingModel").SelectedIndex = 1;
            Assert.Empty(speech.Downloads);
            Assert.Equal(3, devices.ItemCount);
            Assert.Contains("Prefer GPU", devices.Items[1]!.ToString());
            Assert.Contains("local voice engine", Find<TextBlock>("SpeechOptionsStatus").Text);
            Assert.False(Find<Button>("PreviewSpeechButton").IsEnabled);
            var install = Find<Button>("InstallReadingModel");
            Assert.Equal("Install", install.Content);
            Click(install);
            Assert.Equal([SpeechPack.QwenTts], speech.Downloads);
            Assert.True(Find<Button>("PreviewSpeechButton").IsEnabled);
            Assert.Equal(4, devices.ItemCount);
            Assert.Contains("Vulkan", devices.Items[3]!.ToString());
            Assert.DoesNotContain("Verify", Find<ComboBox>("ReadingModel").SelectedItem!.ToString());
            Assert.False(install.IsEnabled);
            Assert.Equal(0, speech.Saves);
            speech.InstallingVoiceRuntime = true;
            Assert.Contains("GitHub", SpeechPackText.DownloadStatus(speech, SpeechPack.QwenTts, .22));
            speech.InstallingVoiceRuntime = false;
            Assert.Contains("ModelScope", SpeechPackText.DownloadStatus(speech, SpeechPack.QwenTts, .35));
            speech.UsingHuggingFace = true;
            Assert.Contains("Hugging Face", SpeechPackText.DownloadStatus(speech, SpeechPack.QwenAsr, .74));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task First_run_pins_devices_independently_and_keeps_skip_in_view()
    {
        var speech = new FakeSpeech { Devices = [new("vulkan", 0, "AMD Radeon RX 7900 XT", 20480, 16000, false, "03")] };
        var window = new FirstRunSpeechWindow(speech, Fast);
        try
        {
            window.Show();
            Render(window, "speech-device-setup");
            Within(window, window.FindControl<Button>("SkipButton")!);
            window.FindControl<ComboBox>("DictationDevice")!.SelectedIndex = 1;
            window.FindControl<ComboBox>("ReadingDevice")!.SelectedIndex = 3;
            Click(window.FindControl<Button>("ApplyButton")!);
            await window.OperationTask;
            Assert.Equal("cpu", speech.Options.DictationDevice);
            Assert.Equal(speech.Devices[0].Key, speech.Options.ReadingDevice);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Reopening_general_voice_options_allows_enabling_a_previously_disabled_pack()
    {
        var speech = new FakeSpeech { Options = new() { ReadingEnabled = false } };
        var window = new SpeechOptionsWindow(speech);
        try
        {
            window.Show();
            Render(window, "speech-options");
            var control = window.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "ReadingEnabled");
            var auto = window.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "AutoReadTranslation");
            Assert.False(control.IsChecked);
            Assert.False(auto.IsEnabled);
            control.IsChecked = true;
            Assert.True(auto.IsEnabled);
            auto.IsChecked = false;
            Render(window, "speech-options-manual");
            Click(window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "SaveSpeechOptions"));
            Assert.True(speech.Options.ReadingEnabled);
            Assert.False(speech.Options.AutoReadTranslation);
            Assert.Empty(speech.Downloads);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task No_avx2_uses_existing_melo_and_never_offers_qwen_voice()
    {
        UiText.Configure("en-US");
        var speech = new FakeSpeech();
        speech.InstalledPacks.Add(SpeechPack.Melo);
        speech.InstalledPacks.Add(SpeechPack.XAsr);
        var window = new FirstRunSpeechWindow(speech, Fast with { SupportsAvx2 = false }) { Width = 440 };
        try
        {
            window.Show();
            Assert.Equal(1, window.FindControl<ComboBox>("ReadingPack")!.ItemCount);
            var asr = window.FindControl<ComboBox>("DictationPack")!;
            var apply = window.FindControl<Button>("ApplyButton")!;
            Assert.Equal("Save and start", apply.Content);
            asr.SelectedIndex = 1;
            Render(window, "speech-setup-english-no-avx");
            Assert.Contains(SpeechPackText.Size(speech.Inspect(SpeechPack.QwenAsr).RemainingBytes), apply.Content!.ToString()!);
            Click(apply);
            await window.OperationTask;
            Assert.Equal([SpeechPack.QwenAsr], speech.Downloads);
            Assert.Equal(SpeechPack.Melo, speech.Options.Reading);
        }
        finally { window.Close(); }
    }
}
