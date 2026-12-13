using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PingYi.Core;
using PingYi.Infrastructure;
using static PingYi.App.CaptureUiText;

namespace PingYi.App;

public partial class SettingsWindow
{
    private ReleaseUpdateInfo? _release;
    private CancellationTokenSource? _updateRequest;
    private bool _preparingUpdate;
    private string? _preparedId;
    internal Func<CancellationToken, Task<ReleaseUpdateInfo>>? CheckRelease { get; set; }
    internal Func<ReleasePackage, IProgress<double>, CancellationToken, Task<string>>? PrepareRelease { get; set; }

    private void InitializeUpdates(AppServices? services)
    {
        if (services is null) return;
        CheckRelease = services.UpdateService.CheckAsync;
        if (DesktopUpdates.ForPublishedApp() is not { } updates) return;
        PrepareRelease = (package, progress, token) => updates.PrepareAsync(services.UpdateService, package, progress, token);
        Closed += (_, _) =>
        {
            if (_preparedId is { } staged && staged != Program.PreparedUpdate) updates.DiscardUnlaunched(staged);
        };
    }

    private void RefreshUpdateLabels()
    {
        UpdateTitle.Text = Pick("软件更新", "Software updates") + "   ·   v" + GitHubReleaseUpdateService.GetCurrentVersion();
        CheckForUpdatesCheckBox.Content = Pick("启动时检查 GitHub 更新", "Check GitHub for updates on startup");
        CheckUpdatesNowButton.Content = Pick("检查更新", "Check for updates");
        InstallUpdateButton.Content = _preparedId is null ? Pick("下载并重启更新", "Download and restart") : Pick("重启更新", "Restart to update");
        CancelUpdateButton.Content = Pick("取消", "Cancel");
        OpenLatestReleaseButton.Content = Pick("查看发布页", "View release");
        if (_updateRequest is not null) return;
        if (_release is null)
            UpdateStatusText.Text = Pick("仅在确认更新后下载程序包。模型和设置会保留。", "Downloads require your confirmation. Models and preferences are kept.");
        else DisplayRelease();
    }

    private void DisplayRelease()
    {
        if (_release is not { } update) return;
        OpenLatestReleaseButton.IsVisible = update.IsUpdateAvailable;
        InstallUpdateButton.IsVisible = update.IsUpdateAvailable && update.Package is not null && PrepareRelease is not null;
        UpdateStatusText.Text = !update.IsUpdateAvailable
            ? Pick($"已是最新版本 v{update.CurrentVersion}。", $"Up to date at v{update.CurrentVersion}.")
            : InstallUpdateButton.IsVisible
                ? Pick($"新版本 v{update.LatestVersion}  ·  {update.Package!.Bytes / 1048576d:0.#} MiB。校验通过后自动重启，保留模型与设置。",
                       $"v{update.LatestVersion}  ·  {update.Package!.Bytes / 1048576d:0.#} MiB. Restarts after verification. Keeps models and settings.")
                : Pick($"发现 v{update.LatestVersion}。当前环境或发布包不支持应用内更新，请查看发布页。",
                       $"v{update.LatestVersion} is available. This environment or release needs a manual update.");
    }

    internal async Task OpenUpdatesAsync()
    {
        if (!GeneralSettingsTab.IsEnabled || _settingsClosed) return;
        SettingsTabs.SelectedItem = GeneralSettingsTab;
        Dispatcher.UIThread.Post(() => UpdateStatusText.BringIntoView(), DispatcherPriority.Loaded);
        await CheckNowAsync();
    }

    private async void CheckUpdatesNowButton_OnClick(object? sender, RoutedEventArgs e) => await CheckNowAsync();

    internal async Task CheckNowAsync()
    {
        if (_updateRequest is not null || _settingsClosed || CheckRelease is null || _preparedId is not null) return;
        using var request = new CancellationTokenSource();
        _updateRequest = request;
        CheckUpdatesNowButton.IsEnabled = InstallUpdateButton.IsVisible = OpenLatestReleaseButton.IsVisible = false;
        _release = null;
        UpdateStatusText.Text = Pick("正在检查 GitHub…", "Checking GitHub…");
        try
        {
            var result = await CheckRelease(request.Token);
            if (_settingsClosed) return;
            _release = result;
            DisplayRelease();
        }
        catch (Exception)
        {
            if (!_settingsClosed) UpdateStatusText.Text = Pick("无法检查 GitHub 更新，请稍后重试。", "Could not check GitHub. Try again later.");
        }
        finally { _updateRequest = null; CheckUpdatesNowButton.IsEnabled = true; }
    }

    private void CancelUpdate_OnClick(object? sender, RoutedEventArgs e) => _updateRequest?.Cancel();
    private void OpenLatestReleaseButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_release is null) return;
        try { Process.Start(new ProcessStartInfo(_release.ReleasePage.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception) { UpdateStatusText.Text = Pick("请在浏览器中打开 ", "Open in your browser ") + _release.ReleasePage; }
    }

    private bool ReadyForRestart()
    {
        if (_services is null) return true; // Headless preview without a desktop lifetime.
        if (Application.Current is not App { CanRestartForUpdate: true } || _changingLanguage ||
            _managedModelOperation is not null || RuntimeHardware.IsBusy)
        {
            UpdateStatusText.Text = Pick("请先完成当前操作，再重启更新。", "Finish the current operation before restarting.");
            return false;
        }
        if (!HasUnsavedChanges(_services.Settings)) return true;
        UpdateStatusText.Text = Pick("请先保存或取消尚未应用的设置，再重启更新。", "Save or discard pending changes before restarting.");
        return false;
    }

    internal bool HasUnsavedChanges(AppSettings current)
    {
        if (ConfigurationCenter.HasUnsavedChanges || _baselineConfiguration != current.ModelConfiguration ||
            (CurrentModelCombo.SelectedItem as CurrentChoice)?.Selection != current.ModelConfiguration?.CurrentModel ||
            (TargetLanguageCombo.SelectedItem as LanguageChoice)?.Code != current.TargetLanguage ||
            HotkeyBox.Text != current.Hotkey || StartMinimizedCheckBox.IsChecked != current.StartMinimized ||
            CheckForUpdatesCheckBox.IsChecked != current.CheckForUpdates) return true;
        var choice = RuntimeHardware.Selection(LocalModels.SelectedModel);
        var original = ManagedMultimodalModels.TryGet(current.ManagedModelPackageId, out var model)
            ? model : ManagedMultimodalModels.Recommended;
        return original != choice.Model || choice.Backend != current.ManagedRuntimeBackend ||
            choice.Device != (current.ManagedRuntimeBackend == "cpu" ? "auto" : current.ManagedRuntimeDevice) || choice.AllowMirrors != current.RuntimeAllowMirrors ||
            choice.MirrorPrefixes != current.RuntimeMirrorPrefixes;
    }

    private async void InstallUpdate_OnClick(object? sender, RoutedEventArgs e) => await InstallUpdateAsync();

    internal async Task InstallUpdateAsync()
    {
        if (_release is not { IsUpdateAvailable: true, Package: { } package } || PrepareRelease is null ||
            _updateRequest is not null || _settingsClosed || !SaveSettingsButton.IsEnabled || !ReadyForRestart()) return;
        using var request = new CancellationTokenSource();
        _updateRequest = request;
        _preparingUpdate = true;
        LocalSettingsTab.IsEnabled = false;
        CancelButtonFeedbackReset(SaveSettingsButton);
        SaveSettingsButton.IsEnabled = CheckUpdatesNowButton.IsEnabled = InstallUpdateButton.IsVisible = false;
        CancelUpdateButton.IsVisible = UpdateProgress.IsVisible = true;
        UpdateProgress.Value = 0;
        UpdateStatusText.Text = Pick("正在下载更新…", "Downloading update…");
        try
        {
            _preparedId ??= await PrepareRelease(package, new Progress<double>(percent =>
            {
                if (_settingsClosed || _updateRequest != request) return;
                UpdateProgress.Value = percent;
                UpdateStatusText.Text = percent == 100
                    ? Pick("正在验证并准备新版…", "Checking and preparing the new version…")
                    : Pick($"正在下载更新  {percent:0}%", $"Downloading update  {percent:0}%");
            }), request.Token);
            request.Token.ThrowIfCancellationRequested();
            if (_settingsClosed || !ReadyForRestart() || _services is null || Application.Current is not App app) return;
            Program.PreparedUpdate = _preparedId;
            await app.ExitAsync();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            if (_preparedId is { } staged) DesktopUpdates.ForPublishedApp()?.DiscardUnlaunched(staged);
            _preparedId = null;
            UpdateStatusText.Text = Pick("已取消更新，当前版本不变。", "Cancelled. Your current version is unchanged.");
        }
        catch (Exception)
        { UpdateStatusText.Text = Pick("更新未完成，已保留当前版本。请重试或查看发布页。", "Could not update. Your version is unchanged. Retry or view the release."); }
        finally
        {
            _preparingUpdate = false;
            _updateRequest = null;
            if (!_settingsClosed)
            {
                LocalSettingsTab.IsEnabled = true;
                CancelUpdateButton.IsVisible = UpdateProgress.IsVisible = false;
                InstallUpdateButton.IsVisible = true;
                CheckUpdatesNowButton.IsEnabled = _preparedId is null;
                SaveSettingsButton.IsEnabled = _managedModelOperation is null && !RuntimeHardware.IsBusy;
                if (_preparedId is not null) InstallUpdateButton.Content = Pick("重启更新", "Restart to update");
            }
        }
    }
}
