using Avalonia.Controls;
using Avalonia.Media;
using PingYi.Core;
using PingYi.Infrastructure;

namespace PingYi.App;

internal sealed partial class RuntimeSetupPanel
{
    internal Button SwitchButton { get; } = new() { Name = "SwitchRuntimeButton" };
    internal Button UninstallButton { get; } = new() { Name = "UninstallRuntimeButton" };
    internal Button DefaultButton { get; } = new() { Name = "DefaultRuntimeButton" };
    internal TextBlock ManagementStatus { get; } = new() { TextWrapping = TextWrapping.Wrap };
    internal Task OperationTask { get; private set; } = Task.CompletedTask;
    public bool IsBusy => _work is not null;
    private Func<string, string, bool, string, IProgress<ManagedModelProgress>, CancellationToken, Task>? _switchRuntime;
    private Func<string, CancellationToken, Task<RuntimeRemovalResult>>? _removeRuntime;
    private Func<string, bool>? _hasDownloaded;
    private Func<AppSettings>? _currentSettings;
    private string? _removalConfirmation;
    private DateTimeOffset _confirmationUntil;
    public event Action<bool>? ActivityChanged;

    private string SelectedBackend => (_backend.SelectedItem as ManagedRuntimeBackend)?.Id ?? ManagedRuntimeBackends.Default.Id;

    private void InitializeManagement(AppServices? services)
    {
        ManagementStatus.Classes.Add("workspace-help");
        Avalonia.Automation.AutomationProperties.SetLiveSetting(ManagementStatus, Avalonia.Automation.AutomationLiveSetting.Polite);
        _currentSettings = services is null ? null : () => services.Settings;
        _switchRuntime = services is null ? null : services.SwitchRuntimeAsync;
        _removeRuntime = services is null ? null : services.UninstallRuntimeAsync;
        _hasDownloaded = _manager is null ? null : _manager.HasDownloadedBackend;
        SwitchButton.Click += async (_, _) => { OperationTask = SwitchAsync(); await OperationTask; };
        UninstallButton.Click += async (_, _) => { OperationTask = UninstallAsync(); await OperationTask; };
        DefaultButton.Click += (_, _) =>
        {
            _selection = "auto";
            Devices.SelectedIndex = 0;
            _backend.SelectedItem = ManagedRuntimeBackends.Default;
            RefreshInfo();
            SelectionChanged?.Invoke();
        };
        SetManagementControls(true);
    }

    // The same control path can be tested without downloading packages or inventing GPU success.
    internal void SetManagementActions(
        Func<string, string, bool, string, IProgress<ManagedModelProgress>, CancellationToken, Task> change,
        Func<string, CancellationToken, Task<RuntimeRemovalResult>> remove, Func<string, bool> hasDownloaded)
    { _switchRuntime = change; _removeRuntime = remove; _hasDownloaded = hasDownloaded; SetControls(); }

    private void SetManagementControls(bool ready)
    {
        SwitchButton.IsEnabled = ready && _switchRuntime is not null;
        UninstallButton.IsEnabled = ready && SelectedBackend != "auto" && _removeRuntime is not null &&
            (_hasDownloaded?.Invoke(SelectedBackend) ?? false);
        DefaultButton.IsEnabled = ready;
    }

    internal Task SwitchAsync()
    {
        if (_switchRuntime is null) return Task.CompletedTask;
        return RunManagementAsync(async token =>
        {
            _removalConfirmation = null;
            await _switchRuntime(SelectedBackend, SelectedDevice, AllowMirrors, MirrorPrefixes,
                RuntimeProgress(), token);
            if (_currentSettings?.Invoke() is { } applied)
            {
                ApplySettings(applied);
                _backend.SelectedItem = ManagedRuntimeBackends.Get(applied.ManagedRuntimeBackend);
            }
            var refreshWarning = await RefreshAfterCommittedOperationAsync(token);
            ManagementStatus.Text = Pick("后端设置已保存。", "Runtime preferences saved.") + refreshWarning;
        });
    }

    internal Task UninstallAsync()
    {
        if (_removeRuntime is null || _work is not null || _closed || _parentBusy) return Task.CompletedTask;
        var backend = SelectedBackend;
        if (_hasDownloaded?.Invoke(backend) != true) return Task.CompletedTask;
        if (_removalConfirmation != backend || DateTimeOffset.UtcNow > _confirmationUntil)
        {
            _removalConfirmation = backend; _confirmationUntil = DateTimeOffset.UtcNow.AddSeconds(10);
            ManagementStatus.Text = Pick($"10 秒内再次点击，确认卸载 {backend} 下载版及独占缓存。保留内置后端和模型。",
                $"Click again within 10 seconds to remove downloaded {backend} and its private cache. Bundled runtimes and models stay.");
            return Task.CompletedTask;
        }
        _removalConfirmation = null;
        return RunManagementAsync(async token =>
        {
            var result = await _removeRuntime(backend, token);
            var saved = _currentSettings?.Invoke();
            _selection = saved?.ManagedRuntimeDevice ?? "auto";
            if (saved is not null) _backend.SelectedItem = ManagedRuntimeBackends.Get(saved.ManagedRuntimeBackend);
            var refreshWarning = await RefreshAfterCommittedOperationAsync(token);
            ManagementStatus.Text = result.CleanupPending
                ? Pick("已停用下载后端，但部分文件被占用，尚未释放全部磁盘空间；退出占用程序后再次清理。内置后端和模型保留。",
                       "Downloaded backend disabled; some files are locked and disk cleanup is pending. Close their owner and retry. Bundled runtimes and models remain.")
                : Pick("已清理所选已下载后端；内置 Vulkan／CPU、模型、配置和系统驱动保留。",
                       "Selected downloaded backend removed. Bundled Vulkan/CPU, models, settings and system drivers retained.");
            ManagementStatus.Text += refreshWarning;
        });
    }

    private async Task<string> RefreshAfterCommittedOperationAsync(CancellationToken token)
    {
        if (_manager is null || _closed) return "";
        try { await RefreshCoreAsync(token); return ""; }
        catch (Exception)
        {
            // The mutation already succeeded. A failed/cancelled presentation refresh must
            // not claim that old preferences were restored or that the operation was cancelled.
            SetDeviceChoices([], null);
            return Pick("\n操作已完成，但设备列表刷新未完成，请点击刷新设备。",
                "\nOperation completed, but device refresh did not. Select Refresh.");
        }
    }

    private IProgress<ManagedModelProgress> RuntimeProgress()
    {
        var operation = _work;
        return new Progress<ManagedModelProgress>(p =>
        {
            if (_closed || _work != operation) return;
            _progress.IsIndeterminate = p.IsIndeterminate;
            _progress.Value = p.Percentage;
            _status.Text = LocalModelPicker.Message(p);
        });
    }

    private async Task RunManagementAsync(Func<CancellationToken, Task> action)
    {
        if (_closed || _parentBusy || _work is not null) return;
        _work = new CancellationTokenSource();
        _status.Text = ManagementStatus.Text = "";
        _progress.IsIndeterminate = true;
        SetControls(); ActivityChanged?.Invoke(true);
        try { await action(_work.Token); }
        catch (OperationCanceledException)
        {
            if (!_closed) ManagementStatus.Text = Pick("已取消，原配置和旧后端文件保留。", "Cancelled; previous settings and backend files retained.");
        }
        catch (Exception error)
        {
            if (!_closed) ManagementStatus.Text = Pick("操作未完成。", "Operation failed. ") + UiText.Error(error);
        }
        finally
        {
            _work.Dispose(); _work = null; _status.Text = "";
            ActivityChanged?.Invoke(false); SetControls();
        }
    }
}
