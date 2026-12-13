using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using PingYi.Core;
using PingYi.Infrastructure;
using static PingYi.App.CaptureUiText;

namespace PingYi.App;

internal enum InitialSetupChoice { None, Ready, ConfigureExisting }

internal sealed class FirstRunSetupWindow : Window
{
    private readonly ConfigureLocalModel _configure;
    private readonly Func<InitialSetupChoice, CancellationToken, Task> _saveChoice;
    private readonly TextBlock _status = new() { Classes = { "workspace-help" }, IsVisible = false };
    private readonly TextBlock _hint = new() { Classes = { "workspace-help" } };
    private readonly ProgressBar _progress = new() { Height = 5, IsVisible = false };
    internal LocalModelPicker Models { get; } = new();
    internal RuntimeSetupPanel Hardware { get; }
    internal ComboBox Backends { get; } = new() { Name = "ManagedRuntimeBackendCombo",
        ItemsSource = ManagedRuntimeBackends.All, SelectedItem = ManagedRuntimeBackends.Default };
    internal Button AutomaticButton { get; } = new() { Name = "AutomaticLocalSetupButton" };
    internal Expander ManualOptions { get; } = new() { Name = "ManualLocalSetupOptions", Classes = { "setup-options" } };
    internal Button ApiButton { get; } = new() { Name = "ConfigureApiButton" };
    internal Button CancelButton { get; } = new() { Name = "CancelModelSetupButton", IsVisible = false };
    internal Task OperationTask { get; private set; } = Task.CompletedTask;
    private CancellationTokenSource? _operation;
    private bool _closeRequested;
    private double? _expandedHeight;
    private int _positionAdjustment;

    internal FirstRunSetupWindow(AppServices services) : this(services.ConfigureLocalModelAsync,
        (_, token) => services.SaveSettingsAsync(services.Settings with { InitialSetupCompleted = true }, token), services) { }

    internal FirstRunSetupWindow(ConfigureLocalModel configure,
        Func<InitialSetupChoice, CancellationToken, Task> saveChoice, AppServices? services = null)
    {
        _configure = configure;
        _saveChoice = saveChoice;
        Title = Pick("截屏释义 · 开始使用", "Screen Insight · Get started");
        Width = 576; Height = 465; MinWidth = 440; MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Classes.Add("workspace");
        Styles.Add(new WorkspaceStyles());

        var settings = services?.Settings ?? new();
        if (services is not null) Models.SetInspector(services.ManagedModels.InspectModelFiles);
        Models.Select(settings.ManagedModelPackageId);
        Backends.SelectedItem = ManagedRuntimeBackends.Get(settings.ManagedRuntimeBackend);
        Hardware = new RuntimeSetupPanel(services?.ManagedModels.Runtimes, Backends, settings, services, firstRun: true);
        ManualOptions.Content = Hardware;
        ManualOptions.PropertyChanged += async (_, e) =>
        {
            if (e.Property != Expander.IsExpandedProperty) return;
            if (ManualOptions.IsExpanded)
            {
                ResizeForOptions(true);
                await Hardware.EnsureDetectedAsync();
            }
            else ResizeForOptions(false);
        };
        Hardware.ActivityChanged += _ => RefreshControls();
        Models.SelectionChanged += RefreshControls;
        Hardware.SelectionChanged += RefreshControls;
        ApiButton.Content = Pick("连接本地或云端 API", "Connect a local or cloud API");
        CancelButton.Content = Pick("取消", "Cancel");
        AutomaticButton.Classes.Add("primary");
        AutomaticButton.MinHeight = 46;
        ApiButton.Classes.Add("ghost");
        CancelButton.Classes.Add("secondary");
        foreach (var button in new[] { AutomaticButton, ApiButton, CancelButton })
        {
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Center;
            AutomationProperties.SetAutomationId(button, button.Name);
            AutomationProperties.SetName(button, button.Content?.ToString() ?? "");
        }
        AutomationProperties.SetAutomationId(ManualOptions, ManualOptions.Name);
        AutomaticButton.Click += (_, _) => Start(InitialSetupChoice.Ready);
        ApiButton.Click += (_, _) => Start(InitialSetupChoice.ConfigureExisting);
        CancelButton.Click += (_, _) => _operation?.Cancel();
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        var heading = new StackPanel { Spacing = 5, Children =
        {
            new TextBlock { Text = Pick("选择本地模型", "Choose a local model"), Classes = { "workspace-title" } },
            new TextBlock { Text = Pick("识字、翻译和图片描述都在这台电脑上完成。", "Read, translate and describe images on this device."),
                Classes = { "workspace-help" } }
        } };
        var options = new ScrollViewer { Classes = { "workspace-page" }, Content = new StackPanel
        {
            Margin = new Thickness(28, 26, 28, 10), Spacing = 20,
            Children = { heading, Models, ManualOptions }
        } };
        var feedback = new ScrollViewer { Classes = { "workspace-page" }, MaxHeight = 72, Content = _status };
        _status.PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) feedback.IsVisible = _status.IsVisible; };
        feedback.IsVisible = false;
        var actions = new StackPanel { Spacing = 9, Margin = new Thickness(28, 10, 28, 20),
            Children = { _hint, _progress, feedback, CancelButton, AutomaticButton, ApiButton } };
        Grid.SetRow(actions, 1);
        Content = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), Children = { options, actions } };
        RefreshControls();
        Closing += (_, e) =>
        {
            if (_operation is null) return;
            e.Cancel = true; _closeRequested = true; _operation.Cancel();
        };
        Closed += (_, _) => Hardware.Cancel();
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            if (_operation is not null) _operation.Cancel(); else Close(InitialSetupChoice.None);
        };
    }

    private void ResizeForOptions(bool expand)
    {
        // Respect manual resizing and keep the footer within the current monitor's work area.
        if (WindowState != WindowState.Normal) return;
        if (!expand)
        {
            if (_expandedHeight == Height)
            {
                Height = 465;
                Position = new PixelPoint(Position.X, Position.Y - _positionAdjustment);
            }
            _expandedHeight = null;
            return;
        }
        if (Height != 465) return;
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen is null) return;
        var area = screen.WorkingArea;
        var scale = screen.Scaling;
        var target = Math.Min(730, Math.Floor(area.Height / scale) - 52);
        if (target <= Height) return;
        var top = Math.Clamp(Position.Y - (int)Math.Round((target - Height) * scale / 2),
            area.Y, Math.Max(area.Y, area.Bottom - (int)Math.Ceiling((target + 48) * scale)));
        _positionAdjustment = top - Position.Y;
        _expandedHeight = Height = target;
        Position = new PixelPoint(Position.X, top);
    }

    private void RefreshControls()
    {
        var busy = _operation is not null;
        AutomaticButton.IsEnabled = Models.IsEnabled = ApiButton.IsEnabled = !busy && !Hardware.IsBusy;
        ManualOptions.IsEnabled = !busy;
        _progress.IsVisible = CancelButton.IsVisible = busy;
        AutomaticButton.IsVisible = !busy;
        _hint.IsVisible = !busy && !_status.IsVisible;
        _hint.Text = Models.ActionHint;
        var backend = (Backends.SelectedItem as ManagedRuntimeBackend ?? ManagedRuntimeBackends.Default);
        var label = Models.ActionLabel;
        AutomaticButton.Content = label;
        AutomationProperties.SetName(AutomaticButton, label);
        ManualOptions.Header = Pick("后端与设备    ·    ", "Runtime & device    ·    ") + backend.LocalizedDisplayName
            + (Hardware.SelectedDevice != "auto" ? Pick("  ·  指定显卡", "  ·  Custom GPU") : "");
        AutomationProperties.SetName(ManualOptions, ManualOptions.Header.ToString());
    }

    private void Start(InitialSetupChoice choice)
    {
        if (_operation is not null || Hardware.IsBusy) return;
        OperationTask = RunAsync(choice);
    }

    private async Task RunAsync(InitialSetupChoice choice)
    {
        using var operation = new CancellationTokenSource();
        _operation = operation;
        Hardware.SetParentBusy(true);
        RefreshControls();
        _progress.IsIndeterminate = true;
        _status.IsVisible = true;
        ThemeResources.Use(_status, TextBlock.ForegroundProperty, "SecondaryTextBrush");
        _status.Text = choice == InitialSetupChoice.Ready
            ? Pick("正在准备本地模型…", "Preparing the local model…")
            : Pick("正在打开 API 设置…", "Opening API settings…");
        var ready = false;
        try
        {
            if (choice == InitialSetupChoice.ConfigureExisting) await _saveChoice(choice, operation.Token);
            else
            {
                await _configure(Hardware.Selection(Models.SelectedModel), new Progress<ManagedModelProgress>(value =>
                {
                    if (!ReferenceEquals(_operation, operation) || !IsVisible) return;
                    _progress.IsIndeterminate = value.IsIndeterminate;
                    _progress.Value = value.Percentage;
                    _status.Text = LocalModelPicker.Message(value);
                }), operation.Token);
            }
            ready = true;
        }
        catch (OperationCanceledException) { _status.Text = Pick("已取消，可继续配置。", "Cancelled. You can retry setup."); }
        catch (Exception error)
        {
            ThemeResources.Use(_status, TextBlock.ForegroundProperty, "DangerTextBrush");
            _status.Text = UiText.Error(error);
        }
        finally
        {
            _operation = null;
            Hardware.SetParentBusy(false);
            Models.Refresh();
            RefreshControls();
        }
        if (ready) Close(choice);
        else if (_closeRequested) Close(InitialSetupChoice.None);
        else _status.BringIntoView();
    }
}
