using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PingYi.Core;
using PingYi.Infrastructure;

namespace PingYi.App;

/// <summary>Local detection is separate from the explicit network installation action.</summary>
internal sealed partial class RuntimeSetupPanel : StackPanel
{
    private readonly RuntimeManager? _manager;
    private readonly ComboBox _backend;
    private readonly StackPanel _deviceRow = new() { Spacing = 6 };
    private readonly TextBlock _runtimeInfo = new() { Classes = { "workspace-help" } };
    private readonly List<Action> _labels = [];
    private bool _applying;
    private IReadOnlyList<RuntimeDevice> _devices = [];
    private string? _detectedBackend;
    internal Expander Advanced { get; } = new() { Classes = { "setup-options" }, Name = "AdvancedRuntimeOptions" };
    private readonly TextBlock _inventory = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    internal ComboBox Devices { get; } = new() { Name = "ExecutionGpuCombo", HorizontalAlignment = HorizontalAlignment.Stretch };
    internal Button DetectButton { get; } = new() { Name = "DetectGpuButton" };
    internal Button InstallButton { get; } = new() { Name = "InstallRuntimeButton" };
    private readonly Button _cancel = new();
    private readonly CheckBox _mirrors = new();
    private readonly TextBox _customMirrors = new() { AcceptsReturn = true, MinHeight = 60, PlaceholderText = "https://your-trusted-relay.example/" };
    private readonly ProgressBar _progress = new() { Height = 4, IsVisible = false };
    private CancellationTokenSource? _work;
    private bool _parentBusy, _closed;
    private bool _hasScanned;
    private string _selection;
    public string SelectedDevice => (Devices.SelectedItem as RuntimeDeviceChoice)?.Value ?? _selection;
    public bool AllowMirrors => _mirrors.IsChecked == true;
    public string MirrorPrefixes => _customMirrors.Text?.Trim() ?? "";

    public RuntimeSetupPanel(RuntimeManager? manager, ComboBox backend, AppSettings settings, AppServices? services = null, bool firstRun = false)
    {
        _manager = manager;
        _backend = backend;
        _selection = SelectedBackend == "cpu" ? "auto" : settings.ManagedRuntimeDevice;
        Spacing = 10;
        AutomationProperties.SetAutomationId(_backend, "ManagedRuntimeBackendCombo");
        _backend.Classes.Add("workspace-field");
        Devices.Classes.Add("workspace-field");
        Devices.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<RuntimeDeviceChoice>((d, _) =>
            new TextBlock { Text = d?.Label, TextTrimming = TextTrimming.CharacterEllipsis });
        _mirrors.IsChecked = settings.RuntimeAllowMirrors;
        _customMirrors.Text = settings.RuntimeMirrorPrefixes;
        _inventory.Classes.Add("workspace-help");
        _status.Classes.Add("workspace-help");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        InitializeManagement(services);

        void Label(Button button, string zh, string en, string style = "secondary")
        {
            button.Classes.Add(style);
            button.Classes.Add("small-action");
            AutomationProperties.SetAutomationId(button, button.Name);
            _labels.Add(() =>
            {
                button.Content = Pick(zh, en);
                AutomationProperties.SetName(button, button.Content.ToString());
            });
        }
        Label(DetectButton, "刷新设备", "Refresh");
        Label(InstallButton, "下载或更新后端", "Install / update");
        Label(SwitchButton, "仅切换后端", "Switch runtime only");
        Label(UninstallButton, "卸载下载版", "Uninstall download", "danger-ghost");
        Label(DefaultButton, "恢复自动", "Reset to auto", "ghost");
        Label(_cancel, "取消", "Cancel");
        var backendLabel = new TextBlock { Classes = { "workspace-section" }, VerticalAlignment = VerticalAlignment.Center };
        var deviceLabel = new TextBlock { Classes = { "workspace-label" } };
        var info = new TextBlock { Classes = { "workspace-help" } };
        var relays = new TextBlock { Classes = { "workspace-help" } };
        var mirrorLabel = new TextBlock { TextWrapping = TextWrapping.Wrap };
        _mirrors.Content = mirrorLabel;
        _mirrors.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        _mirrors.IsCheckedChanged += (_, _) => _customMirrors.IsVisible = relays.IsVisible = AllowMirrors;
        _customMirrors.IsVisible = relays.IsVisible = AllowMirrors;
        _labels.Add(() =>
        {
            backendLabel.Text = Pick("运行后端", "Runtime");
            deviceLabel.Text = Pick("执行显卡", "GPU");
            AutomationProperties.SetName(_backend, backendLabel.Text);
            AutomationProperties.SetName(Devices, deviceLabel.Text);
            AutomationProperties.SetAutomationId(Devices, Devices.Name);
            Advanced.Header = Pick("高级设置", "Advanced settings");
            mirrorLabel.Text = Pick("GitHub 超时时允许备用下载源", "Allow download relays if GitHub times out");
            relays.Text = Pick("默认使用 ghfast.top、ghproxy.net。可填写其他 HTTPS 前缀，每行一个。只传输公开后端包，按官方 SHA-256 校验。", "Defaults to ghfast.top and ghproxy.net. Optional HTTPS prefixes, one per line. Only public packages are transferred and checked against official SHA-256.");
            AutomationProperties.SetName(_customMirrors, Pick("备用下载源", "Download relays"));
            info.Text = Pick("更新只下载运行包。CUDA 和 ROCm 需兼容驱动。", "Updates download runtime files only. CUDA and ROCm need compatible drivers.")
                + (firstRun ? "" : Pick(" 切换后端会保留当前模型。", " Switching the runtime keeps the configured model."));
        });
        var heading = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { backendLabel, DefaultButton } };
        Grid.SetColumn(DefaultButton, 1);
        Children.Add(heading);
        _deviceRow.Children.Add(deviceLabel);
        _deviceRow.Children.Add(Devices);
        Children.Add(new Border
        {
            Classes = { "preference-group" }, Padding = new Thickness(14, 12),
            Child = new StackPanel { Spacing = 8, Children = { _backend, _deviceRow, _runtimeInfo } }
        });
        var tools = new WrapPanel();
        foreach (var button in new[] { DetectButton, InstallButton, SwitchButton, UninstallButton })
        {
            button.Margin = new Thickness(0, 0, 6, 6);
            tools.Children.Add(button);
        }
        SwitchButton.IsVisible = UninstallButton.IsVisible = !firstRun;
        Advanced.Content = new StackPanel { Spacing = 9, Margin = new Thickness(0, 8, 0, 0),
            Children = { tools, info, _mirrors, relays, _customMirrors, _inventory } };
        Children.Add(Advanced);
        var activity = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 10, Children = { _progress, _cancel } };
        Grid.SetColumn(_cancel, 1);
        _progress.VerticalAlignment = VerticalAlignment.Center;
        _cancel.PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) activity.IsVisible = _cancel.IsVisible; };
        activity.IsVisible = false;
        Children.Add(activity);
        Children.Add(_status);
        Children.Add(ManagementStatus);
        foreach (var text in new[] { ManagementStatus, _status, _inventory })
        {
            text.IsVisible = false;
            text.PropertyChanged += (_, e) => { if (e.Property == TextBlock.TextProperty) text.IsVisible = !string.IsNullOrEmpty(text.Text); };
        }
        DetectButton.Click += async (_, _) => await RefreshAsync();
        InstallButton.Click += async (_, _) => await InstallAsync();
        _cancel.Click += (_, _) => _work?.Cancel();
        _backend.SelectionChanged += BackendChanged;
        Devices.SelectionChanged += (_, _) =>
        {
            if (Devices.SelectedItem is not RuntimeDeviceChoice choice || _selection == choice.Value) return;
            _selection = choice.Value;
            RefreshInfo();
            SelectionChanged?.Invoke();
        };
        RefreshLanguage();
        SetControls();
    }

    internal event Action? SelectionChanged;
    internal event Action? InventoryChanged;
    internal string? DetectedBackend => _detectedBackend;
    internal IReadOnlyList<RuntimeDevice> DetectedDevices => _devices;
    internal LocalSetupSelection Selection(ManagedMultimodalModel model) =>
        new(model, SelectedBackend, SelectedBackend == "cpu" ? "auto" : SelectedDevice, AllowMirrors, MirrorPrefixes);

    private static string Pick(string zh, string en) => UiText.IsEnglish ? en : zh;
    internal void RefreshLanguage()
    {
        foreach (var label in _labels) label();
        _backend.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<ManagedRuntimeBackend>((b, _) =>
            new TextBlock { Text = b?.LocalizedDisplayName, TextTrimming = TextTrimming.CharacterEllipsis });
        SetDeviceChoices(_devices, _detectedBackend);
    }

    private async void BackendChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_closed || _parentBusy || _work is not null || _applying) return;
        _selection = "auto"; _removalConfirmation = null;
        _hasScanned = false;
        _status.Text = ManagementStatus.Text = "";
        SetDeviceChoices([], null);
        SetControls();
        SelectionChanged?.Invoke();
        await RefreshAsync();
    }
    public void SetParentBusy(bool busy) { _parentBusy = busy; SetControls(); }
    internal void ApplySettings(AppSettings settings)
    {
        _applying = true;
        try
        {
            _backend.SelectedItem = ManagedRuntimeBackends.Get(settings.ManagedRuntimeBackend);
            _selection = SelectedBackend == "cpu" ? "auto" : settings.ManagedRuntimeDevice;
            _mirrors.IsChecked = settings.RuntimeAllowMirrors;
            _customMirrors.Text = settings.RuntimeMirrorPrefixes;
            _hasScanned = false;
            SetDeviceChoices([], null);
            SetControls();
        }
        finally { _applying = false; }
    }
    private void SetControls()
    {
        var ready = !_closed && !_parentBusy && _work is null;
        DetectButton.IsEnabled = InstallButton.IsEnabled = Devices.IsEnabled = _mirrors.IsEnabled = _customMirrors.IsEnabled = ready;
        _backend.IsEnabled = ready;
        SetManagementControls(ready);
        _cancel.IsVisible = _progress.IsVisible = _work is not null;
    }
    internal Task EnsureDetectedAsync() => _hasScanned ? Task.CompletedTask : RefreshAsync();

    public async Task RefreshAsync()
    {
        if (_manager is null || _work is not null || _closed || _parentBusy) return;
        await RunManagementAsync(RefreshCoreAsync);
    }

    private async Task RefreshCoreAsync(CancellationToken token)
    {
        if (_manager is null) return;
        if (SelectedBackend == "cpu")
        {
            _inventory.Text = "";
            _hasScanned = true;
            SetDeviceChoices([], _manager.Find("cpu")?.Backend);
            return;
        }
        var hardware = await _manager.DetectAsync(true, token);
        _inventory.Text = string.Join('\n', hardware.Select(gpu => gpu.ToString()));
        var runtime = await _manager.RecommendedInstalledAsync(SelectedBackend, _selection, token);
        var devices = runtime is null ? [] : await _manager.ListDevicesAsync(runtime, token);
        token.ThrowIfCancellationRequested();
        _hasScanned = true;
        SetDeviceChoices(devices, runtime?.Backend);
    }
    private void RefreshInfo()
    {
        var cpu = SelectedBackend == "cpu";
        var unavailable = !cpu && _selection != "auto"
            && !_devices.Any(d => d.IsHardwareGpu && RuntimeDeviceChoice.Encode(d, _devices) == _selection);
        _deviceRow.IsVisible = !cpu && (_selection != "auto" || _devices.Any(d => d.IsHardwareGpu));
        DefaultButton.IsVisible = SelectedBackend != "auto" || _selection != "auto";
        _runtimeInfo.Text = unavailable
            ? Pick("请刷新设备，重新选择已保存的显卡。", "Refresh devices and reselect the saved GPU.")
            : _hasScanned && _detectedBackend is null
                ? Pick("应用时将下载所需后端。", "The required runtime will be downloaded on apply.")
            : _hasScanned && _detectedBackend != "cpu" && !_devices.Any(d => d.IsHardwareGpu)
                ? Pick("未找到兼容显卡，请检查驱动或选择 CPU。", "No compatible GPU found. Check the driver or select CPU.")
            : cpu ? Pick("只使用处理器，无需独立显卡。", "Uses the processor without a GPU.")
            : SelectedBackend == "auto" && _selection == "auto"
                ? Pick("优先使用可用显卡，必要时回退到 CPU。", "Prefer a compatible GPU and fall back to CPU.")
                : Pick("使用指定设备或后端，失败时不自动切换。", "Use the selected device or runtime without automatic fallback.");
        ToolTip.SetTip(Devices, (Devices.SelectedItem as RuntimeDeviceChoice)?.Label);
    }

    internal void SetDeviceChoices(IReadOnlyList<RuntimeDevice> devices, string? backend)
    {
        _devices = devices;
        _detectedBackend = backend;
        var previous = _selection;
        var choices = new List<RuntimeDeviceChoice> { new("auto", Pick("自动选择显卡", "Automatic GPU selection")) };
        choices.AddRange(devices.Where(d => d.IsHardwareGpu).Select(d => new RuntimeDeviceChoice(
            RuntimeDeviceChoice.Encode(d, devices), $"{d.Name} · {d.TotalMiB / 1024d:0.#} GiB · {d.Id}")));
        if (previous != "auto" && choices.All(c => c.Value != previous))
            choices.Add(new(previous, Pick("已保存的显卡待确认", "Saved GPU needs verification")));
        Devices.ItemsSource = choices;
        Devices.SelectedItem = choices.First(c => c.Value == previous);
        RefreshInfo();
        InventoryChanged?.Invoke();
    }

    private Task InstallAsync()
    {
        if (_manager is null) return Task.CompletedTask;
        return RunManagementAsync(async token =>
        {
            var runtime = await _manager.UpdateAsync(SelectedBackend, SelectedDevice, AllowMirrors,
                MirrorPrefixes.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries),
                RuntimeProgress(), token);
            var warning = await RefreshAfterCommittedOperationAsync(token);
            ManagementStatus.Text = Pick("后端已安装，请应用模型完成验证。", "Runtime installed. Apply the model to verify it.") + $" {runtime.Backend} · {runtime.Tag}" + warning;
        });
    }
    public void Cancel()
    {
        _closed = true;
        _backend.SelectionChanged -= BackendChanged;
        _work?.Cancel();
    }
}
