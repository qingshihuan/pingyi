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
        Assert.Equal("dictation-missing", (await services.ReadRuntimeStatusAsync(default)).Dictation.Readiness.Reason);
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
            Assert.Equal("dictation-missing", card.State.Reason);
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
