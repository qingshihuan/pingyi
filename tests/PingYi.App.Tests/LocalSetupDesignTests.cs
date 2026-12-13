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
        }, (_, _) => throw new InvalidOperationException("Unexpected API setup"))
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
            models.Select("qwen35-08b-q4");
            models.Select("qwen35-2b-q4");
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
            UiText.Configure(language);
            window.RuntimeBackend.SelectedItem = ManagedRuntimeBackends.Cpu;
            Assert.Equal("auto", hardware.SelectedDevice);
            Assert.False(hardware.Devices.IsEffectivelyVisible);
            hardware.Advanced.IsExpanded = true;
            Frame(window, "local-advanced-" + language);
            window.SelectApiSettings();
            Assert.Equal(1, window.FindControl<TabControl>("SettingsTabs")!.SelectedIndex);
            Assert.True(window.FindControl<Grid>("SettingsFooter")!.IsVisible);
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
