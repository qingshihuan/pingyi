using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PingYi.Core;
using PingYi.Infrastructure;
using Xunit;

namespace PingYi.App.Tests;

public sealed class FirstRunSpeechFlowTests
{
    [AvaloniaFact]
    public async Task LocalPresets_reuse_existing_speech_packs_when_test_models_are_available()
    {
        if (Environment.GetEnvironmentVariable("PINGYI_SETUP_TEST_SPEECH") is not { Length: > 0 } source) return;
        var original = new SpeechPackages(Path.Combine(source, "models", "speech"));
        var asr = original.Installed(SpeechPack.QwenAsr) ? SpeechPack.QwenAsr : SpeechPack.QwenAsrOnnx;
        if (!original.Installed(asr) || !original.Installed(SpeechPack.QwenTts)) return;
        using var isolated = new IsolatedProfile();
        await using var services = await AppServices.CreateAsync();
        UiText.Configure("zh-CN");
        var packs = new SpeechPackages(Path.Combine(services.Paths.ModelDirectory, "speech"));
        foreach (var pack in new[] { asr, SpeechPack.QwenTts })
        {
            foreach (var name in SpeechPackage.Get(pack).Files)
            {
                var target = Path.Combine(packs.Folder(pack), name);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(Path.Combine(original.Folder(pack), name), target);
            }
        }
        services.Speech.Save(new SpeechOptions(asr, SpeechPack.QwenTts, "Serena"));
        await services.SaveSettingsAsync(services.Settings with
        {
            ManagedModelPackageId = "qwen35-2b-q4", ManagedRuntimeBackend = "auto", UiLanguage = "zh-CN"
        });
        var window = new SettingsWindow(services) { Width = 1080, Height = 820 };
        try
        {
            window.Show();
            window.FindControl<TabControl>("SettingsTabs")!.SelectedIndex = 2;
            await window.RefreshRuntimeStatusAsync(true);
            var asrState = services.Speech.Inspect(asr).Supported ? "已安装" : "不支持";
            Assert.Equal(SpeechPackText.Name(asr) + " · " + asrState, window.FindControl<TextBlock>("PresetDictation")!.Text);
            var engine = services.Speech.Inspect(SpeechPack.QwenTts);
            var state = !engine.Supported ? "不支持" : engine.VoiceRuntimePending ? "待安装引擎" : "已安装";
            Assert.Equal("Qwen3-TTS Q4 · " + state, window.FindControl<TextBlock>("PresetReading")!.Text);
            Assert.Equal("Serena · 1.0×", window.FindControl<TextBlock>("PresetVoice")!.Text);
            Assert.False(services.Speech.Busy);
            if (Environment.GetEnvironmentVariable("PINGYI_UI_ARTIFACTS") is { Length: > 0 } directory)
            {
                Directory.CreateDirectory(directory);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                while (window.RuntimeHardware.IsBusy) await Task.Delay(50, timeout.Token);
                await Task.Delay(350);
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                using var frame = window.CaptureRenderedFrame();
                Assert.NotNull(frame);
                frame.Save(Path.Combine(directory, "local-presets-installed.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
                var panel = window.FindControl<Border>("LocalPresetPanel")!;
                using var preset = new Avalonia.Media.Imaging.RenderTargetBitmap(Avalonia.PixelSize.FromSize(panel.Bounds.Size, 1));
                preset.Render(panel);
                preset.Save(Path.Combine(directory, "local-presets-panel.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task LocalPresets_show_saved_voice_and_refresh_without_applying_a_translation_draft()
    {
        using var isolated = new IsolatedProfile();
        await using var services = await AppServices.CreateAsync();
        UiText.Configure("zh-CN");
        await services.SaveSettingsAsync(services.Settings with
        {
            ManagedRuntimeBackend = "cpu", ManagedModelPackageId = "qwen35-2b-q4", UiLanguage = "zh-CN"
        });
        var saved = services.Settings;
        services.Speech.Save(new SpeechOptions(SpeechPack.QwenAsr, SpeechPack.QwenTts, "Serena", 125));
        var root = Path.Combine(services.Paths.ModelDirectory, "speech");
        var window = new SettingsWindow(services);
        try
        {
            window.Show();
            window.FindControl<TabControl>("SettingsTabs")!.SelectedIndex = 2;
            await window.RefreshRuntimeStatusAsync(true);
            string? Value(string key) => window.FindControl<TextBlock>("Preset" + key)!.Text;
            Assert.Equal(services.Speech.Inspect(SpeechPack.QwenAsr).Supported
                ? "Qwen3-ASR GGUF · 未下载" : "Qwen3-ASR GGUF · 不支持", Value("Dictation"));
            Assert.Contains("Qwen3-TTS", Value("Reading"));
            Assert.Equal("Serena · 1.25×", Value("Voice"));
            Assert.Equal("仅 CPU", Value("Runtime"));
            Assert.False(Directory.Exists(root));
            Assert.False(services.Speech.Busy);
            var picker = window.FindControl<LocalModelPicker>("LocalModels")!;
            picker.Select("qwen35-08b-q4");
            window.ConfigurationCenter.KeyEditor.Text = "synthetic-editor-draft";
            var shortcut = window.FindControl<Button>("LocalSpeechOptionsButton")!;
            Assert.True(shortcut.IsEffectivelyVisible);
            Click(shortcut);
            await WaitForAsync(() => window.OwnedWindows.OfType<SpeechOptionsWindow>().Any());
            var dialog = Assert.Single(window.OwnedWindows.OfType<SpeechOptionsWindow>());
            dialog.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "DictationEnabled").IsChecked = false;
            Click(dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "SaveSpeechOptions"));
            await WaitForAsync(() => Value("Dictation") == "Qwen3-ASR GGUF · 未启用");
            Assert.Equal("qwen35-08b-q4", picker.SelectedModel.Id);
            Assert.Contains("2B", Value("Translation"));
            Assert.True(window.FindControl<Border>("PresetDraft")!.IsVisible);
            Assert.Equal("synthetic-editor-draft", window.ConfigurationCenter.KeyEditor.Text);
            Assert.False(services.Speech.Options.DictationEnabled);
            Assert.False(Directory.Exists(root));
            Assert.Equal(saved, services.Settings);
            Assert.False(services.ManagedModels.HasRunningOwnedBackend);

            var pack = SpeechPackage.Get(SpeechPack.XAsr);
            Directory.CreateDirectory(root);
            var part = Path.Combine(root, pack.Id + "." + pack.Assets.Single().Hash[..12] + ".part");
            File.WriteAllBytes(part, [1, 2]);
            services.Speech.Save(new SpeechOptions(Speaker: "Ryan", Speed: 75));
            await window.RefreshRuntimeStatusAsync();
            Assert.Equal("X-ASR · 可续传", Value("Dictation"));
            Assert.Equal("MeloTTS · 未下载", Value("Reading"));
            Assert.Equal("中英女声 · 0.75×", Value("Voice"));
            UiText.Configure("en-US");
            Assert.Equal("X-ASR · Resume", Value("Dictation"));
            Assert.Equal("ZH/EN female · 0.75×", Value("Voice"));
            Assert.Equal("qwen35-08b-q4", picker.SelectedModel.Id);
            Assert.Equal("synthetic-editor-draft", window.ConfigurationCenter.KeyEditor.Text);
            Assert.Equal(2, new FileInfo(part).Length);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Dictation_refresh_uses_the_selected_pack_without_audio_or_network_and_settings_open_from_details()
    {
        using var isolated = new IsolatedProfile();
        await using var services = await AppServices.CreateAsync();
        UiText.Configure("zh-CN");
        var original = services.Settings;
        var initial = await services.ReadRuntimeStatusAsync(default);
        Assert.Equal("dictation-missing", initial.Dictation.Readiness.Reason);
        Assert.False(services.Speech.Busy);
        Assert.False(services.Speech.HasSavedOptions);
        var speechRoot = Path.Combine(services.Paths.ModelDirectory, "speech");
        Assert.False(Directory.Exists(speechRoot));
        var packs = new SpeechPackages(speechRoot);
        Directory.CreateDirectory(speechRoot);
        const SpeechPack pack = SpeechPack.XAsr;
        var asset = SpeechPackage.Get(pack).Assets.Single();
        var partial = packs.Folder(pack) + "." + asset.Hash[..12] + ".part";
        File.WriteAllBytes(partial, [1, 2]);
        var partialState = await services.ReadRuntimeStatusAsync(default);
        Assert.Equal("dictation-partial", partialState.Dictation.Readiness.Reason);
        Assert.False(initial.SameState(partialState));
        Assert.True(initial.SameModels(partialState));
        Directory.CreateDirectory(packs.Folder(pack));
        foreach (var (item, size) in new[] { ("encoder.int8.onnx", 155278641), ("decoder.onnx", 11309084),
                     ("joiner.int8.onnx", 2581422), ("tokens.txt", 58806) })
        {
            using var stub = File.Create(Path.Combine(packs.Folder(pack), item));
            stub.SetLength(size);
        }
        Assert.True((await services.ReadRuntimeStatusAsync(default)).Dictation.Readiness.IsReady);
        services.Speech.Save(new SpeechOptions { DictationEnabled = false });
        Assert.Equal("dictation-disabled", (await services.ReadRuntimeStatusAsync(default)).Dictation.Readiness.Reason);
        services.Speech.Save(new SpeechOptions(SpeechPack.QwenAsr));
        var expectedReason = services.Speech.Inspect(SpeechPack.QwenAsr).Supported
            ? "dictation-missing" : "dictation-unsupported";
        Assert.Equal(expectedReason, (await services.ReadRuntimeStatusAsync(default)).Dictation.Readiness.Reason);
        Assert.False(services.Speech.Busy);
        Assert.Equal(original, services.Settings);

        var settings = new SettingsWindow(services);
        try
        {
            settings.Show();
            settings.SelectRuntimeStatus();
            await settings.RefreshRuntimeStatusAsync(true);
            var page = settings.FindControl<RuntimeStatusView>("RuntimeStatusPage")!;
            var card = page.GetLogicalDescendants().OfType<ModeStatusCard>().Single(c => c.ModeId == "dictation");
            Assert.Equal(expectedReason, card.State.Reason);
            Assert.Contains(page.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text?.Contains("Qwen3-ASR") == true);
            var open = page.GetLogicalDescendants().OfType<Button>().Single(b => b.Content is "语音设置" or "Voice settings");
            Click(open);
            await WaitForAsync(() => settings.OwnedWindows.OfType<SpeechOptionsWindow>().Any());
            var dialog = Assert.Single(settings.OwnedWindows.OfType<SpeechOptionsWindow>());
            dialog.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "DictationEnabled").IsChecked = false;
            Click(dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "SaveSpeechOptions"));
            await WaitForAsync(() => page.Snapshot.Dictation.Readiness.Reason == "dictation-disabled");
            Assert.True(settings.FindControl<Expander>("RuntimeStatusExpander")!.IsExpanded);
            Assert.False(services.Speech.Busy);
        }
        finally { settings.Close(); }
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (int i = 0; i < 200 && !condition(); i++) await Task.Delay(15);
        Assert.True(condition());
    }

    [AvaloniaFact]
    public async Task Only_saving_a_verified_current_API_model_opens_speech_setup()
    {
        using var isolated = new IsolatedProfile();
        await using var services = await AppServices.CreateAsync();
        var settings = new SettingsWindow(services);
        try
        {
            var profile = new ModelServiceProfile("fixture", "Fixture", "https://example.invalid/v1",
                defaultModel: "fixture", models: [new("fixture", true, true)]);
            await services.SaveSettingsAsync(services.Settings with
                { ModelConfiguration = new ModelConfiguration(services: [profile]) });
            settings.LoadSettings(services.Settings);
            settings.BeginApiSetup();
            settings.Show();
            var save = settings.FindControl<Button>("SaveSettingsButton")!;
            Click(save);
            await WaitForAsync(() => save.IsEnabled);
            Assert.False(services.Settings.InitialSetupCompleted);
            Assert.Empty(settings.OwnedWindows.OfType<FirstRunSpeechWindow>());
            settings.FindControl<ComboBox>("CurrentModelCombo")!.SelectedIndex = 1;
            Click(save);
            await WaitForAsync(() => settings.OwnedWindows.OfType<FirstRunSpeechWindow>().Any());
            var speech = Assert.Single(settings.OwnedWindows.OfType<FirstRunSpeechWindow>());
            Assert.True(services.Settings.InitialSetupCompleted);
            Assert.True(services.IsInitialSetupActive);
            Assert.Contains("API", speech.FindControl<TextBlock>("HardwareHint")!.Text);
            var committed = services.Settings;
            Click(speech.FindControl<Button>("SkipButton")!);
            await WaitForAsync(() => !services.IsInitialSetupActive);
            Assert.Equal(committed, services.Settings);
            Assert.False(services.Speech.HasSavedOptions);
            Assert.False(Directory.Exists(Path.Combine(services.Paths.ModelDirectory, "speech")));
        }
        finally { settings.Close(); }
    }

    // Opt in with a directory containing a verified managed-vlm tree. The test
    // copies only the two pinned weights and runs synthetic vision/text probes.
    [AvaloniaFact]
    public async Task Local_setup_hands_the_verified_runtime_to_speech_when_test_weights_are_provided()
    {
        if (Environment.GetEnvironmentVariable("PINGYI_SETUP_TEST_MODELS") is not { Length: > 0 } source) return;
        using var isolated = new IsolatedProfile();
        await using var services = await AppServices.CreateAsync();
        await using var coordinator = new CaptureCoordinator(services);
        var model = ManagedMultimodalModels.Recommended;
        var folder = services.ManagedModels.GetModelDirectory(model);
        Directory.CreateDirectory(folder);
        foreach (var file in new[] { model.ModelFile, model.ProjectorFile })
            File.Copy(Path.Combine(source, model.Id, file.FileName), Path.Combine(folder, file.FileName));
        Assert.True((await services.ManagedModels.GetStatusAsync(model)).IsInstalled);
        Assert.True(services.ManagedModels.HasBundledRuntime);
        UiText.Configure("zh-CN");
        var home = new MainWindow(services, coordinator);
        try
        {
            home.Show();
            await WaitForAsync(() => home.OwnedWindows.OfType<FirstRunSetupWindow>().Any());
            var first = Assert.Single(home.OwnedWindows.OfType<FirstRunSetupWindow>());
            Assert.Empty(home.OwnedWindows.OfType<FirstRunSpeechWindow>());
            Click(first.AutomaticButton);
            await first.OperationTask.WaitAsync(TimeSpan.FromMinutes(5));
            Assert.True(services.Settings.InitialSetupCompleted);
            await WaitForAsync(() => home.OwnedWindows.OfType<FirstRunSpeechWindow>().Any());
            var second = Assert.Single(home.OwnedWindows.OfType<FirstRunSpeechWindow>());
            Assert.True(services.IsInitialSetupActive);
            Assert.True(services.ManagedModels.HasRunningOwnedBackend);
            var hardware = services.ManagedModels.GetSpeechHardware(services.Settings);
            Assert.True(hardware.AvailableMiB > 0);
            Assert.NotEqual(TranslationLoad.Unknown, hardware.Translation);
            Assert.Equal(services.ManagedModels.IsRunningOnGpu, hardware.Translation != TranslationLoad.Cpu);
            Dispatcher.UIThread.RunJobs();
            second.UpdateLayout();
            if (Environment.GetEnvironmentVariable("PINGYI_UI_ARTIFACTS") is { Length: > 0 } directory)
            {
                Directory.CreateDirectory(directory);
                using var frame = second.CaptureRenderedFrame();
                Assert.NotNull(frame);
                frame.Save(Path.Combine(directory, "speech-setup-device.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            }
            Click(second.FindControl<Button>("SkipButton")!);
            await WaitForAsync(() => !services.IsInitialSetupActive);
            var saved = await services.SettingsStore.LoadAsync();
            Assert.True(saved.InitialSetupCompleted);
            Assert.Equal(model.Id, saved.ModelConfiguration!.CurrentModel!.ModelId);
            Assert.False(services.Speech.HasSavedOptions);
            Assert.False(Directory.Exists(Path.Combine(services.Paths.ModelDirectory, "speech")));
        }
        finally { home.Close(); }
    }

    private sealed class IsolatedProfile : IDisposable
    {
        private readonly string? _config = Environment.GetEnvironmentVariable("PINGYI_CONFIG_DIR");
        private readonly string? _models = Environment.GetEnvironmentVariable("PINGYI_MODEL_DIR");
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("pingyi-first-run-");
        public IsolatedProfile()
        {
            Environment.SetEnvironmentVariable("PINGYI_CONFIG_DIR", _root.FullName);
            Environment.SetEnvironmentVariable("PINGYI_MODEL_DIR", Path.Combine(_root.FullName, "models"));
        }
        public void Dispose()
        {
            Environment.SetEnvironmentVariable("PINGYI_CONFIG_DIR", _config);
            Environment.SetEnvironmentVariable("PINGYI_MODEL_DIR", _models);
            _root.Delete(true);
        }
    }
}
