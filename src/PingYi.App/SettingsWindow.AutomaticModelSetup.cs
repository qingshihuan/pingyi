using Avalonia.Controls;
using Avalonia.Interactivity;
using PingYi.Core;
using PingYi.Infrastructure;

namespace PingYi.App;

public partial class SettingsWindow
{
    internal ConfigureLocalModel? ConfigureLocal { get; set; }
    internal Task AutomaticModelSetupTask { get; private set; } = Task.CompletedTask;

    private async void AutomaticLocalSetup_OnClick(object? sender, RoutedEventArgs e)
    {
        AutomaticModelSetupTask = RunAutomaticLocalSetupAsync();
        await AutomaticModelSetupTask;
    }

    internal async Task RunAutomaticLocalSetupAsync()
    {
        if (ConfigureLocal is null || _settingsClosed || _managedModelOperation is not null || _preparingUpdate) return;
        if (RuntimeHardware.IsBusy)
        {
            SetGlobalStatus(CaptureUiText.Pick("设备操作正在进行，请完成后再自动配置。", "Finish the current device operation before automatic setup."), false);
            return;
        }
        using var operation = new CancellationTokenSource();
        AppSettings? configured = null;
        _managedModelOperation = operation;
        SetManagedModelBusy(true);
        AutomaticLocalSetupProgress.IsIndeterminate = true;
        SetInlineStatus(AutomaticLocalSetupStatus, CaptureUiText.Pick("正在检测并准备本地模型…", "Detecting and preparing the local model…"), "SecondaryTextBrush");
        try
        {
            var progress = new Progress<ManagedModelProgress>(value =>
            {
                if (_settingsClosed || !ReferenceEquals(_managedModelOperation, operation)) return;
                AutomaticLocalSetupProgress.IsIndeterminate = value.IsIndeterminate;
                if (!value.IsIndeterminate) AutomaticLocalSetupProgress.Value = value.Percentage;
                SetInlineStatus(AutomaticLocalSetupStatus, LocalModelPicker.Message(value), "SecondaryTextBrush");
            });
            var settings = await ConfigureLocal(RuntimeHardware.Selection(LocalModels.SelectedModel), progress, operation.Token);
            if (_settingsClosed) return;
            ApplyAutomaticLocalSetupResult(settings);
            var complete = CaptureUiText.Pick("已通过识字和翻译验证，已设为当前模型。", "OCR and translation verified. Current model updated.");
            SetInlineStatus(AutomaticLocalSetupStatus, complete, "SuccessTextBrush");
            ToolTip.SetTip(AutomaticLocalSetupStatus, null);
            configured = settings;
        }
        catch (OperationCanceledException)
        {
            if (!_settingsClosed) SetInlineStatus(AutomaticLocalSetupStatus,
                CaptureUiText.Pick("已取消，原配置保留；已下载部分可继续使用或续传。", "Cancelled. Previous settings retained; downloads can be reused or resumed."), "WarningTextBrush");
        }
        catch (Exception error)
        {
            if (!_settingsClosed)
            {
                SetInlineStatus(AutomaticLocalSetupStatus, UiText.Error(error), "DangerTextBrush");
                ToolTip.SetTip(AutomaticLocalSetupStatus, UiText.Error(error));
            }
        }
        finally
        {
            _managedModelOperation = null;
            if (!_settingsClosed)
            {
                SetManagedModelBusy(false);
                LocalModels.Refresh();
                RefreshLocalSelection(retainMessage: true);
                await RuntimeHardware.EnsureDetectedAsync();
                await RefreshRuntimeStatusAsync(true);
            }
        }
        if (configured != null) await ContinueSetupAsync(configured, local: true);
    }

    internal void ApplyAutomaticLocalSetupResult(AppSettings settings)
    {
        // Update only the committed local model; preserve API/key, hotkey and general-setting drafts.
        _isLoadingSettings = true;
        try
        {
            _baselineConfiguration = settings.ModelConfiguration;
            if (settings.ModelConfiguration is { } configuration) ConfigurationCenter.UpdateCurrentModelContext(configuration);
            if (ManagedMultimodalModels.TryGet(settings.ManagedModelPackageId, out var model))
            {
                LocalModels.Select(model.Id);
                var current = new CurrentChoice(new(ModelConfiguration.Managed, model.Id),
                    CaptureUiText.Pick("本地托管 · ", "Managed local · ") + model.LocalizedDisplayName);
                CurrentModelCombo.ItemsSource = CurrentModelCombo.Items.OfType<CurrentChoice>()
                    .Where(choice => choice.Selection?.ServiceId != ModelConfiguration.Managed).Append(current).ToArray();
                CurrentModelCombo.SelectedItem = current;
            }
            SetLocalPresets(settings);
            RuntimeHardware.ApplySettings(settings);
            MigrationNoticeText.Text = settings.ModelConfiguration?.MigrationNotice;
        }
        finally { _isLoadingSettings = false; }
    }
}
