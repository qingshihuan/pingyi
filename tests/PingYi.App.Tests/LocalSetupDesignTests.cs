using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Threading;
using PingYi.Core;
using PingYi.Infrastructure;
using Xunit;

namespace PingYi.App.Tests;

public class LocalSetupDesignTests
{
    [AvaloniaTheory]
    [InlineData("zh-CN", 576, false)]
    [InlineData("en-US", 440, true)]
    public async Task Wizard_honors_lightweight_selection_with_manual_or_automatic_runtime(string language, int width, bool dark)
    {
        UiText.Configure(language);
        LocalSetupSelection? applied = null;
        var owner = new Window();
        var window = new FirstRunSetupWindow((selection, _, _) =>
        {
            applied = selection;
            return Task.FromResult(new AppSettings());
        })
        { Width = width, RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light };
        try
        {
            owner.Show();
            var completed = window.ShowDialog<InitialSetupChoice>(owner);
            var options = window.Models.Children.OfType<RadioButton>().ToArray();
            Assert.Equal(2, options.Length);
            Assert.True(options[0].IsChecked);
            await PreviewAsync(window, "wizard-" + language);
            options[1].IsChecked = true;
            Assert.False(options[0].IsChecked);
            Assert.False(window.ManualOptions.IsExpanded);
            Frame(window, "setup-light-" + language);
            if (!dark)
            {
                window.ManualOptions.IsExpanded = true;
                window.Backends.SelectedItem = ManagedRuntimeBackends.Cpu;
                Assert.False(window.Hardware.Advanced.IsExpanded);
                Assert.False(window.Hardware.Devices.IsEffectivelyVisible);
                await PreviewAsync(window, "setup-cpu-" + language);
            }
            Assert.Null(applied);
            window.AutomaticButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(InitialSetupChoice.Ready, await completed);
            Assert.Equal("qwen35-08b-q4", applied!.Model.Id);
            Assert.Equal(dark ? "auto" : "cpu", applied.Backend);
            Assert.Equal("auto", applied.Device);
        }
        finally { window.Close(); owner.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("zh-CN", 1040, 760, false)]
    [InlineData("en-US", 720, 480, true)]
    public async Task Local_settings_keep_pinned_gpu_and_collapse_maintenance_until_requested(string language, int width, int height, bool dark)
    {
        UiText.Configure(language);
        RuntimeDevice[] devices = [new("vulkan", "Vulkan0", "AMD Radeon RX 6650 XT", 8192, 6000),
            new("vulkan", "Vulkan1", "AMD Radeon RX 7900 XT", 20480, 18000)];
        var saved = RuntimeDeviceChoice.Encode(devices[0], devices);
        var window = new SettingsWindow { Width = width, Height = height,
            RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light };
        try
        {
            window.LoadSettings(new AppSettings { ManagedModelPackageId = "qwen35-2b-q4", ManagedRuntimeDevice = saved });
            window.Show();
            var models = window.FindControl<LocalModelPicker>("LocalModels")!;
            models.SetInspector(m => (m.IsRecommended, false));
            window.FindControl<TabControl>("SettingsTabs")!.SelectedIndex = 2;
            var hardware = window.RuntimeHardware;
            hardware.SetDeviceChoices(devices, "vulkan");
            var gpu = window.FindControl<TextBlock>("PresetGpu")!;
            var runtime = window.FindControl<TextBlock>("PresetRuntime")!;
            var pending = window.FindControl<Border>("PresetDraft")!;
            Assert.Contains("6650 XT", gpu.Text);
            Assert.Contains("Vulkan0", gpu.Text);
            Assert.DoesNotContain(saved, gpu.Text);
            Assert.Contains("Vulkan", runtime.Text);
            Assert.False(pending.IsVisible);
            models.Select("qwen35-08b-q4");
            Assert.True(pending.IsVisible);
            Assert.Contains("Qwen3.5 2B", window.FindControl<TextBlock>("PresetTranslation")!.Text);
            models.Select("qwen35-2b-q4");
            Assert.False(pending.IsVisible);
            Assert.Equal(saved, hardware.SelectedDevice);
            Assert.False(hardware.Advanced.IsExpanded);
            Assert.False(window.FindControl<Expander>("ManagedModelExpander")!.IsExpanded);
            Assert.False(window.FindControl<Expander>("RuntimeStatusExpander")!.IsExpanded);
            Assert.False(window.FindControl<Grid>("SettingsFooter")!.IsVisible);
            Assert.Equal(3, hardware.Devices.ItemCount);
            await PreviewAsync(window, "local-models-" + language);
            Assert.True(hardware.Devices.IsEffectivelyVisible);
            var action = window.FindControl<Button>("AutomaticLocalSetupButton")!;
            var position = action.TranslatePoint(default, window)!.Value;
            Assert.InRange(position.Y, 0, height - action.Bounds.Height);
            Assert.Equal(models.ActionLabel, action.Content);
            UiText.Configure(dark ? "zh-CN" : "en-US");
            Assert.Equal(saved, hardware.SelectedDevice);
            Assert.Equal(dark ? "听写模型" : "Dictation", window.FindControl<TextBlock>("PresetDictationLabel")!.Text);
            Assert.Contains("6650 XT", gpu.Text);
            UiText.Configure(language);
            window.RuntimeBackend.SelectedItem = ManagedRuntimeBackends.Cpu;
            Assert.Equal("auto", hardware.SelectedDevice);
            Assert.False(hardware.Devices.IsEffectivelyVisible);
            Assert.True(pending.IsVisible);
            Assert.Contains("6650 XT", gpu.Text);
            Assert.Contains("Vulkan", runtime.Text);
            hardware.Advanced.IsExpanded = true;
            Frame(window, "local-advanced-" + language);
            window.SelectApiSettings();
            Assert.Equal(1, window.FindControl<TabControl>("SettingsTabs")!.SelectedIndex);
            Assert.True(window.FindControl<Grid>("SettingsFooter")!.IsVisible);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void LocalPresets_use_saved_values_and_never_identify_a_reordered_GPU_by_index()
    {
        UiText.Configure("zh-CN");
        var window = new SettingsWindow { Width = 1080, Height = 820 };
        try
        {
            window.Show();
            window.FindControl<TabControl>("SettingsTabs")!.SelectedIndex = 2;
            var translation = window.FindControl<TextBlock>("PresetTranslation")!;
            var gpu = window.FindControl<TextBlock>("PresetGpu")!;
            var runtime = window.FindControl<TextBlock>("PresetRuntime")!;
            var pending = window.FindControl<Border>("PresetDraft")!;
            var hardware = window.RuntimeHardware;
            RuntimeDevice[] devices = [new("vulkan", "Vulkan0", "AMD Radeon RX 6650 XT", 8192, 6000),
                new("vulkan", "Vulkan1", "AMD Radeon RX 7900 XT", 20480, 18000)];
            hardware.SetDeviceChoices(devices, "vulkan");
            Assert.Contains("默认", translation.Text);
            Assert.Equal("自动 · Vulkan", runtime.Text);
            Assert.Contains("自动 · AMD Radeon RX 7900 XT", gpu.Text);
            Assert.Equal("auto", hardware.SelectedDevice);
            Assert.False(pending.IsVisible);
            hardware.Devices.SelectedIndex = 1;
            Assert.Contains("7900 XT", gpu.Text);
            Assert.True(pending.IsVisible);

            var saved = new AppSettings { ManagedRuntimeBackend = "vulkan", ManagedModelPackageId = "qwen35-08b-q4",
                ManagedRuntimeDevice = RuntimeDeviceChoice.Encode(devices[1], devices) };
            window.LoadSettings(saved);
            hardware.SetDeviceChoices(devices, "vulkan");
            Assert.Contains("0.8B", translation.Text);
            Assert.DoesNotContain("自动", runtime.Text);
            Assert.Contains("7900 XT", gpu.Text);
            Assert.False(pending.IsVisible);
            hardware.SetDeviceChoices([devices[0], devices[1] with { Name = "Changed GPU" }], "vulkan");
            Assert.Equal("Vulkan1 · 待确认", gpu.Text);
            Assert.Null(ToolTip.GetTip(gpu));
            Assert.Equal(saved.ManagedRuntimeDevice, hardware.SelectedDevice);
            window.LoadSettings(saved with { ManagedRuntimeBackend = "cpu" });
            Assert.Equal("仅 CPU", runtime.Text);
            Assert.Equal("不使用显卡", gpu.Text);
            Assert.False(pending.IsVisible);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("zh-CN")]
    [InlineData("en-US")]
    public void LocalPresets_resize_without_overlapping_or_hiding_the_speech_shortcut(string language)
    {
        UiText.Configure(language);
        var window = new SettingsWindow { Width = 1080, Height = 620 };
        try
        {
            window.Show();
            window.FindControl<TabControl>("SettingsTabs")!.SelectedIndex = 2;
            window.FindControl<LocalModelPicker>("LocalModels")!.Select("qwen35-08b-q4");
            window.RuntimeHardware.SetDeviceChoices([new("cuda12", "CUDA0",
                "NVIDIA GeForce RTX 4090 Laptop GPU with an unusually long display name", 16384, 8000)], "cuda12");
            var heading = window.FindControl<Border>("PresetDraft")!;
            var open = window.FindControl<Button>("LocalSpeechOptionsButton")!;
            var panel = window.FindControl<Border>("LocalPresetPanel")!;
            var speech = window.FindControl<Grid>("SpeechPresets")!;
            var translation = window.FindControl<Grid>("TranslationPresets")!;
            foreach (var width in new[] { 1080, 720, 1080 })
            {
                window.Width = width;
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.True(heading.IsEffectivelyVisible && open.IsEffectivelyVisible);
                Assert.True(heading.TranslatePoint(new Point(heading.Bounds.Width, 0), panel)!.Value.X <=
                    open.TranslatePoint(default, panel)!.Value.X);
                Assert.True(open.TranslatePoint(new Point(open.Bounds.Width, 0), panel)!.Value.X < panel.Bounds.Width);
                Assert.Equal(width == 720 ? 1 : 0, Grid.GetRow(speech));
                Assert.True(width == 720 ? translation.Bounds.Bottom <= speech.Bounds.Top :
                    translation.Bounds.Right <= speech.Bounds.Left);
                Assert.Contains("long display name", window.FindControl<TextBlock>("PresetGpu")!.Text);
                Frame(window, $"preset-draft-{width}-{language}");
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Restart_guard_checks_model_settings_and_keys_without_changing_the_editor()
    {
        var current = new AppSettings
        {
            ModelConfiguration = new()
            {
                Services = [new("api", "Demo", "https://example.invalid/v1/chat/completions",
                    defaultModel: "demo", models: [new("demo", true, true)])],
                CurrentModel = new("api", "demo")
            }
        };
        var window = new SettingsWindow();
        try
        {
            window.Show();
            window.LoadSettings(new());
            Assert.False(window.HasUnsavedChanges(new()));
            window.LoadSettings(current);
            Assert.False(window.HasUnsavedChanges(current));
            window.FindControl<LocalModelPicker>("LocalModels")!.Select("qwen35-08b-q4");
            Assert.True(window.HasUnsavedChanges(current));
            window.LoadSettings(current);
            window.RuntimeBackend.SelectedItem = ManagedRuntimeBackends.Cpu;
            Assert.True(window.HasUnsavedChanges(current));
            window.LoadSettings(current);
            var check = window.FindControl<CheckBox>("CheckForUpdatesCheckBox")!;
            check.IsChecked = true;
            Assert.True(window.HasUnsavedChanges(current));
            check.IsChecked = false;
            Assert.False(window.HasUnsavedChanges(current));
            window.ConfigurationCenter.KeyEditor.Text = "draft-value";
            Assert.True(window.HasUnsavedChanges(current));
            Assert.Equal("draft-value", window.ConfigurationCenter.KeyEditor.Text);
            Assert.Empty(window.ConfigurationCenter.PendingKeys);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Update_check_is_explicit_and_preparation_is_cancellable()
    {
        UiText.Configure("zh-CN");
        var calls = 0;
        var window = new SettingsWindow();
        try
        {
            var version = new Version(99, 1, 2);
            var package = new ReleasePackage(version, "test.zip", 80000000, new string('f', 64));
            window.CheckRelease = _ => Task.FromResult(new ReleaseUpdateInfo(new(1, 0, 0), version,
                new("https://github.com/qingshihuan/pingyi/releases/tag/v99.1.2"), true, package));
            window.PrepareRelease = async (_, _, token) =>
            {
                calls++;
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return "";
            };
            window.Show();
            Assert.False(window.FindControl<Button>("InstallUpdateButton")!.IsVisible);
            await window.OpenUpdatesAsync();
            Assert.True(window.FindControl<Button>("InstallUpdateButton")!.IsVisible);
            Assert.Equal(0, calls);
            Frame(window, "update-available-zh-CN");
            var operation = window.InstallUpdateAsync();
            await window.InstallUpdateAsync();
            Assert.Equal(1, calls);
            var cancel = window.FindControl<Button>("CancelUpdateButton")!;
            Assert.True(cancel.IsVisible);
            cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await operation;
            Assert.False(cancel.IsVisible);
            Assert.True(window.FindControl<Button>("SaveSettingsButton")!.IsEnabled);
            Assert.Contains("已取消", window.FindControl<TextBlock>("UpdateStatusText")!.Text);
            Assert.Null(Program.PreparedUpdate);
        }
        finally { window.Close(); }
    }

    private static async Task PreviewAsync(Window window, string name)
    {
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PINGYI_UI_ARTIFACTS")))
        {
            // Let the native Expander chevron finish rotating before exporting the preview.
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            await Task.Delay(400);
        }
        Frame(window, name);
    }

    private static void Frame(Window window, string name)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        var directory = Environment.GetEnvironmentVariable("PINGYI_UI_ARTIFACTS");
        if (string.IsNullOrWhiteSpace(directory)) return;
        Directory.CreateDirectory(directory);
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        frame.Save(Path.Combine(directory, name + ".png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }
}
