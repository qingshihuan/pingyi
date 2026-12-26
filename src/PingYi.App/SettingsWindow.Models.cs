using System.Diagnostics;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using PingYi.Core;
using static PingYi.App.CaptureUiText;

namespace PingYi.App;

public partial class SettingsWindow
{
    internal RuntimeSetupPanel RuntimeHardware { get; private set; } = null!;
    internal ComboBox RuntimeBackend { get; } = new()
    {
        Name = "ManagedRuntimeBackendCombo", ItemsSource = ManagedRuntimeBackends.All,
        SelectedItem = ManagedRuntimeBackends.Default
    };

    private void InitializeLocalSetup(AppServices? services)
    {
        RuntimeHardware = new RuntimeSetupPanel(services?.ManagedModels.Runtimes, RuntimeBackend,
            services?.Settings ?? new(), services);
        RuntimeHost.Content = RuntimeHardware;
        if (services is not null) LocalModels.SetInspector(services.ManagedModels.InspectModelFiles);
        LocalModels.SelectionChanged += SelectionChanged;
        RuntimeHardware.SelectionChanged += SelectionChanged;
        RuntimeHardware.ActivityChanged += busy =>
        {
            if (_settingsClosed) return;
            LocalModels.IsEnabled = AutomaticLocalSetupButton.IsEnabled = !busy && _managedModelOperation is null;
            SaveSettingsButton.IsEnabled = !busy && _managedModelOperation is null && !_preparingUpdate;
        };
        void SelectionChanged()
        {
            if (!_isLoadingSettings && _managedModelOperation is null) RefreshLocalSelection();
        }
    }

    private void LoadLocalSelection(AppSettings settings)
    {
        LocalModels.Select(settings.ManagedModelPackageId);
        RuntimeHardware.ApplySettings(settings);
        RefreshLocalSelection();
    }

    private void UpdateLocalFooter()
    {
        LocalFooter.IsVisible = LocalSettingsTab.IsSelected;
        SettingsFooter.IsVisible = !LocalFooter.IsVisible;
        if (!LocalFooter.IsVisible) return;
        _ = RuntimeHardware.EnsureDetectedAsync();
    }

    private void RefreshLocalLabels()
    {
        LocalTitle.Text = Pick("本地模型", "Local models");
        LocalModelHint.Text = Pick("选择模型和运行设备，验证通过后用于识字、翻译和图片描述。",
            "Choose a model and device for recognition, translation and image descriptions.");
        ManagedModelExpander.Header = Pick("模型文件与来源", "Model files and source");
        RuntimeStatusExpander.Header = Pick("运行状态", "Runtime status");
        ManagedModelFolderButton.Content = Pick("打开模型文件夹", "Open model folder");
        ManagedModelSourceButton.Content = Pick("查看模型来源", "View model source");
        AutomaticLocalSetupCancelButton.Content = Pick("取消", "Cancel");
        LocalModels.Refresh();
        RefreshLocalSelection();
    }

    private void RefreshLocalSelection(bool retainMessage = false)
    {
        var model = LocalModels.SelectedModel;
        ManagedModelSummaryText.Text = $"{model.LocalizedDisplayName}\n{model.Quantization}  ·  {model.License}\n{model.LocalizedHardwareHint}\n"
            + Pick("优先从魔搭下载，超时或持续低速时自动切换到 Hugging Face。", "ModelScope first, then Hugging Face on timeout or sustained slow speeds.");
        AutomaticLocalSetupButton.Content = LocalModels.ActionLabel;
        AutomationProperties.SetName(AutomaticLocalSetupButton, LocalModels.ActionLabel);
        if (!retainMessage && _managedModelOperation is null)
        {
            ToolTip.SetTip(AutomaticLocalSetupStatus, null);
            SetInlineStatus(AutomaticLocalSetupStatus, LocalModels.ActionHint, "SecondaryTextBrush");
        }
    }

    private void ManagedModelCancelButton_OnClick(object? sender, RoutedEventArgs e) => _managedModelOperation?.Cancel();
    private void ManagedModelFolderButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_services is null) return;
        var directory = _services.ManagedModels.GetModelDirectory(LocalModels.SelectedModel);
        Directory.CreateDirectory(directory);
        Process.Start(new ProcessStartInfo { FileName = directory, UseShellExecute = true });
    }
    private void ManagedModelSourceButton_OnClick(object? sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo { FileName = LocalModels.SelectedModel.ModelScopePageUrl, UseShellExecute = true });

    private void SetManagedModelBusy(bool busy)
    {
        if (busy) CancelButtonFeedbackReset(SaveSettingsButton);
        RuntimeHardware.SetParentBusy(busy);
        LocalModels.IsEnabled = ManagedModelExpander.IsEnabled = RuntimeStatusExpander.IsEnabled = !busy;
        AutomaticLocalSetupButton.IsVisible = AutomaticLocalSetupButton.IsEnabled = SaveSettingsButton.IsEnabled = !busy;
        CurrentModelSettingsTab.IsEnabled = ApiSettingsTab.IsEnabled = HotkeySettingsTab.IsEnabled = GeneralSettingsTab.IsEnabled = !busy;
        AutomaticLocalSetupCancelButton.IsVisible = AutomaticLocalSetupProgress.IsVisible = busy;
    }
}
