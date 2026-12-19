using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.Markup.Xaml;
using SkiaSharp;
using PingYi.Core;
using PingYi.Infrastructure;

namespace PingYi.App;

public partial class App : Application
{
    internal static SingleInstanceCoordinator? SingleInstance { get; set; }

    private AppServices? _services;
    private Window? _mainWindow;
    private Window? _settingsWindow;
    private IMainWindowShell? _mainShell;
    private CaptureCoordinator? _captureCoordinator;
    private TrayIcon? _trayIcon;
    private bool _isExiting;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        UiText.Configure(UiText.Auto);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            RegisterShutdown(desktop);
            InitializeDesktop(desktop);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private async void InitializeDesktop(IClassicDesktopStyleApplicationLifetime desktop)
    {
        try
        {
            _services = await AppServices.CreateAsync();
            if (_isExiting) { await _services.DisposeAsync(); return; }
            _services.StartBrowserBridge();
            UiText.Configure(_services.Settings.UiLanguage);
            _captureCoordinator = new CaptureCoordinator(_services);
            var args = desktop.Args ?? [];
            var updating = args.Any(arg => arg.StartsWith(DesktopUpdates.ActivationPrefix, StringComparison.Ordinal));
            var recovery = args.Contains("--update-failed");
            var openSettings = args.Contains("--settings", StringComparer.OrdinalIgnoreCase);
            _mainWindow = new MainWindow(_services, _captureCoordinator, OpenSettingsWindowAsync);
            _mainShell = (IMainWindowShell)_mainWindow;
            ((MainWindow)_mainWindow).ExitRequested = ExitAsync;
            _mainWindow.Closing += (_, eventArgs) =>
            {
                if (_isExiting)
                {
                    return;
                }

                eventArgs.Cancel = true;
                _mainWindow.Hide();
            };
            desktop.MainWindow = _mainWindow;
            _trayIcon = CreateTrayIcon();
            SingleInstance?.SetHandler(async command =>
                await Dispatcher.UIThread.InvokeAsync(() => HandleExternalCommandAsync(command)));

            _services.HotkeyService.Pressed += (_, _) =>
            {
                var timing = new CaptureTiming();
                timing.Mark("hotkey_received");
                Dispatcher.UIThread.Post(() =>
                {
                    if (!_isExiting) _ = _captureCoordinator.StartCaptureAsync(_mainShell, timing: timing);
                });
            };
            _ = StartHotkeyAsync();

            if (_services.Settings.StartMinimized && !openSettings && !updating && !recovery)
            {
                _mainWindow.Hide();
            }
            else
            {
                _mainWindow.Show();
                _mainWindow.Activate();
            }

            UiText.LanguageChanged += RefreshTrayLanguage;
            if (OperatingSystem.IsWindows())
                Dispatcher.UIThread.Post(() =>
                {
                    if (_isExiting || _captureCoordinator.IsCapturingScreen) return;
                    try { CaptureOverlayWarmup.Run(); }
                    catch { /* Optional warmup must not prevent normal capture or startup. */ }
                }, DispatcherPriority.ApplicationIdle);
            if (openSettings) await OpenSettingsWindowAsync();
            // A desktop custom shortcut must also work when this is the first process.
            if (SingleInstanceCoordinator.CommandFromArguments(desktop.Args ?? []) == "capture")
                await _captureCoordinator.StartCaptureAsync(_mainShell);

            if (updating && DesktopUpdates.ForPublishedApp()?.ConfirmLaunch(args) != true)
            {
                await ExitAsync();
                return;
            }
            if (recovery)
                _mainShell.SetGlobalStatus(CaptureUiText.Pick("更新未能启动，已返回原版本。", "The update failed to start. The previous version was restored."), true);
            else if (updating)
                _mainShell.SetGlobalStatus(CaptureUiText.Pick("已完成更新。", "Update complete."), false);
            else if (_services.Settings.CheckForUpdates)
            {
                _ = CheckForUpdatesAsync(userInitiated: false);
            }
        }
        catch (Exception exception)
        {
            if (_isExiting) return;
            if (desktop.Args?.Any(a => a.StartsWith(DesktopUpdates.ActivationPrefix, StringComparison.Ordinal)) == true)
            {
                await ExitAsync();
                return;
            }
            _mainWindow = new MainWindow();
            _mainShell = (IMainWindowShell)_mainWindow;
            ((MainWindow)_mainWindow).ExitRequested = ExitAsync;
            _mainShell.SetGlobalStatus(
                UiText.IsEnglish
                    ? $"Initialization failed: {UiText.Error(exception)}"
                    : $"初始化失败：{UiText.Error(exception)}",
                isError: true);
            desktop.MainWindow = _mainWindow;
            _mainWindow.Show();
            _mainWindow.Activate();
        }
    }

    private async Task StartHotkeyAsync()
    {
        try
        {
            if (_isExiting || _services is null) return;
            await _services.HotkeyService.StartAsync(_services.Settings.Hotkey);
            if (_isExiting) { await _services.HotkeyService.StopAsync(); return; }
            _services.HotkeyRegistrationError = null;
            _mainShell?.SetGlobalStatus(_services.HotkeyService is DesktopManagedHotkeyService
                ? LinuxDesktopUi.ExternalShortcutHelp : "快捷键已启用", isError: false);
        }
        catch (Exception exception)
        {
            if (_isExiting) return;
            _services!.HotkeyRegistrationError = exception;
            _mainShell?.SetGlobalStatus(LinuxDesktopUi.DescribeError(exception), isError: true);
        }
    }

    private TrayIcon CreateTrayIcon()
    {
        var showItem = new NativeMenuItem(UiText.IsEnglish ? "Open Screen Insight" : $"打开 {AppEdition.ProductName}");
        showItem.Click += (_, _) => ShowMainWindow();
        var captureItem = new NativeMenuItem(UiText.T("截图翻译"));
        captureItem.Click += (_, _) => { if (!_isExiting) _ = _captureCoordinator!.StartCaptureAsync(_mainShell); };
        var qrItem = new NativeMenuItem(UiText.Get("String.DecodeQrCode"));
        qrItem.Click += (_, _) => { if (!_isExiting) _ = _captureCoordinator!.StartCaptureAsync(_mainShell, CapturePurpose.DecodeQrCode); };
        var updateItem = new NativeMenuItem(UiText.IsEnglish ? "Check for updates" : "检查更新");
        updateItem.Click += (_, _) => _ = CheckForUpdatesAsync(userInitiated: true);
        var exitItem = new NativeMenuItem(CaptureUiText.Pick("退出并释放资源", "Quit and release resources"));
        exitItem.Click += async (_, _) => await ExitAsync();

        var menu = new NativeMenu();
        menu.Add(captureItem);
        var typeItem = new NativeMenuItem(CaptureUiText.Pick("输入翻译与听写", "Type or dictate"));
        typeItem.Click += (_, _) => { if (!_isExiting) _captureCoordinator?.OpenInput(_mainShell); };
        menu.Add(typeItem);
        menu.Add(qrItem);
        menu.Add(showItem);
        menu.Add(updateItem);
        menu.Add(new NativeMenuItemSeparator());
        menu.Add(exitItem);
        var tray = new TrayIcon
        {
            Icon = CreateWindowIcon(),
            ToolTipText = $"{(UiText.IsEnglish ? "Screen Insight" : AppEdition.ProductName)} · {_services?.Settings.Hotkey ?? AppSettings.DefaultHotkey}",
            Menu = menu,
            IsVisible = true
        };
        tray.Clicked += (_, _) => ShowMainWindow();
        return tray;
    }

    private static WindowIcon CreateWindowIcon()
    {
        try
        {
            using var stream = AssetLoader.Open(new Uri("avares://PingYi.App/Assets/screen-insight-icon.png"));
            return new WindowIcon(stream);
        }
        catch
        {
            return CreateLegacyWindowIcon();
        }
    }

    private static WindowIcon CreateLegacyWindowIcon()
    {
        using var bitmap = new SKBitmap(32, 32);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(new SKColor(37, 99, 235));
        using var paint = new SKPaint { Color = SKColors.White, StrokeWidth = 2.5f, IsAntialias = true, Style = SKPaintStyle.Stroke };
        canvas.DrawLine(7, 12, 7, 7, paint);
        canvas.DrawLine(7, 7, 12, 7, paint);
        canvas.DrawLine(20, 7, 25, 7, paint);
        canvas.DrawLine(25, 7, 25, 12, paint);
        canvas.DrawLine(7, 20, 7, 25, paint);
        canvas.DrawLine(7, 25, 12, 25, paint);
        canvas.DrawLine(20, 25, 25, 25, paint);
        canvas.DrawLine(25, 25, 25, 20, paint);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return new WindowIcon(new MemoryStream(data.ToArray()));
    }

    private void ShowMainWindow()
    {
        if (_isExiting || _mainWindow is null || _captureCoordinator?.IsCapturingScreen == true)
        {
            return;
        }

        _mainWindow.Show();
        _mainWindow.WindowState = WindowState.Normal;
        _mainWindow.Activate();
    }

    private async Task HandleExternalCommandAsync(string command)
    {
        if (_isExiting) return;
        try
        {
            switch (command)
            {
                case "capture" when _captureCoordinator is not null && _mainShell is not null:
                    await _captureCoordinator.StartCaptureAsync(_mainShell);
                    break;
                case "settings":
                    await OpenSettingsWindowAsync();
                    break;
                default:
                    ShowMainWindow();
                    break;
            }
        }
        catch (Exception exception)
        {
            ShowMainWindow();
            _mainShell?.SetGlobalStatus(LinuxDesktopUi.DescribeError(exception), isError: true);
        }
    }

    private Task OpenSettingsWindowAsync() => OpenSettingsWindowAsync(false);

    internal Task OpenSettingsWindowAsync(bool runtimeStatus, bool api = false)
    {
        if (_isExiting || _captureCoordinator?.IsCapturingScreen == true) return Task.CompletedTask;
        if (_services is null || _mainWindow is null) return Task.CompletedTask;
        ShowMainWindow();
        if (_settingsWindow is not null)
        {
            if (runtimeStatus && _settingsWindow is SettingsWindow current) current.SelectRuntimeStatus();
            if (api && _settingsWindow is SettingsWindow editor) editor.SelectApiSettings();
            _settingsWindow.Show();
            _settingsWindow.WindowState = WindowState.Normal;
            _settingsWindow.Activate();
            return Task.CompletedTask;
        }
        var settingsWindow = new SettingsWindow(_services);
        if (runtimeStatus) settingsWindow.SelectRuntimeStatus();
        if (api) settingsWindow.SelectApiSettings();
        _settingsWindow = settingsWindow;
        settingsWindow.Closed += (_, _) => _settingsWindow = null;
        settingsWindow.Show(_mainWindow);
        return Task.CompletedTask;
    }

    private void RefreshTrayLanguage(object? sender, EventArgs e)
    {
        if (_isExiting) return;
        _trayIcon?.Dispose();
        _trayIcon = CreateTrayIcon();
    }

    internal bool CanRestartForUpdate =>
        !_isExiting && _services is { IsInitialSetupActive: false, IsRuntimeMaintenance: false }
        && !_services.Speech.Busy
        && _captureCoordinator is { IsCapturingScreen: false, HasActiveOperation: false, HasPendingInput: false };

    private async Task CheckForUpdatesAsync(bool userInitiated)
    {
        if (_services is null)
        {
            return;
        }

        try
        {
            if (userInitiated)
            {
                await OpenSettingsWindowAsync();
                if (_settingsWindow is SettingsWindow settings) await settings.OpenUpdatesAsync();
                return;
            }
            var update = await _services.UpdateService.CheckAsync();
            if (update.IsUpdateAvailable)
            {
                _mainShell?.SetGlobalStatus(CaptureUiText.Pick(
                    $"截屏释义 {update.LatestVersion} 已发布，可在通用设置中更新。",
                    $"Screen Insight {update.LatestVersion} is available in General settings."), false);
            }
        }
        catch (Exception) when (!userInitiated)
        {
            // Opt-in background checks stay quiet when the device is offline.
        }
        catch (Exception exception)
        {
            ShowMainWindow();
            _mainShell?.SetGlobalStatus(LinuxDesktopUi.DescribeError(exception), isError: true);
        }
    }

}
