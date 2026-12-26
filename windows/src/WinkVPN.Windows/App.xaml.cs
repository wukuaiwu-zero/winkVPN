using System.IO;
using System.Net;
using System.Windows;
using System.Windows.Threading;
using WinkVPN.Core.Runner;
using WinkVPN.Core.Server;
using WinkVPN.Core.Storage;
using WinkVPN.Windows.Platform;
using WinkVPN.Windows.Themes;
using WinkVPN.Windows.ViewModels;
using Application = System.Windows.Application;

namespace WinkVPN.Windows;

public partial class App : Application
{
    private readonly CancellationTokenSource _appCts = new();
    private SettingsStore? _store;
    private WindowsGatewayManager? _gateway;
    private WinkController? _controller;
    private LocalApiServer? _apiServer;
    private bool _lanApiAccessible;
    private SingleInstancePipe? _instancePipe;
    private TrayController? _tray;
    private MainWindow? _mainWindow;
    private int _exiting;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        SessionEnding += (_, _) => PerformSyncShutdown();

        var startMinimized = e.Args.Any(a =>
            a.Equals("--minimized", StringComparison.OrdinalIgnoreCase)
            || a.Equals("-minimized", StringComparison.OrdinalIgnoreCase));
        var noTray = e.Args.Any(a =>
            a.Equals("--no-tray", StringComparison.OrdinalIgnoreCase));
        var waitPort = e.Args.Any(a =>
            a.Equals("--wait-port", StringComparison.OrdinalIgnoreCase));
        var customDataDir = ExtractArgValue(e.Args, "--data-dir");

        if (waitPort)
        {
            await SingleInstancePipe.WaitUntilReleasedAsync(TimeSpan.FromSeconds(6));
        }
        else if (!noTray && SingleInstancePipe.TrySignalExistingInstance(showWindow: !startMinimized))
        {
            Shutdown(0);
            return;
        }

        try
        {
            _store = new SettingsStore(customDataDir);
            var settings = _store.Get();

            ThemeManager.Apply(settings.Theme);
            ThemeManager.EnsureSystemThemeListener();

            var (corePath, coreWarn) = await Task.Run(() => EnsureCoreSafe(_store.DataDir));
            _gateway = new WindowsGatewayManager();
            var supervisor = new WindowsProcessSupervisor();
            var runner = new SingBoxRunner(corePath, _store.DataDir, supervisor);

            if (!string.IsNullOrEmpty(coreWarn))
                runner.AppendLog("[WinkVPN] " + coreWarn);

            var gw = _gateway;
            _ = Task.Run(() => gw.RepairLogonLimit());

            _controller = await Task.Run(() => new WinkController(
                _store,
                runner,
                gw,
                onState: UpdateTrayTooltip,
                onExit: () => Dispatcher.InvokeAsync(RequestExit)));

            // Start embedded LAN Kestrel HTTP API server for Android App & mobile browser remote.
            try
            {
                _apiServer = await LocalApiServer.StartAsync(_controller, IPAddress.Any, settings.HttpPort, _appCts.Token);
                _lanApiAccessible = true;
                runner.AppendLog($"[WinkVPN] LAN remote API listening on http://0.0.0.0:{_apiServer.ListeningPort}");
            }
            catch (Exception apiEx)
            {
                runner.AppendLog($"[WinkVPN] 局域网遥控接口端口 {settings.HttpPort} 占用 ({apiEx.Message})，尝试随机局域网端口");
                try
                {
                    _apiServer = await LocalApiServer.StartAsync(_controller, IPAddress.Any, 0, _appCts.Token);
                    _lanApiAccessible = true;
                    runner.AppendLog($"[WinkVPN] LAN remote API fallback on http://0.0.0.0:{_apiServer.ListeningPort}");
                }
                catch (Exception lanEx)
                {
                    runner.AppendLog($"[WinkVPN] 局域网随机端口启动失败 ({lanEx.Message})，回退仅本机端口");
                    try
                    {
                        _apiServer = await LocalApiServer.StartAsync(_controller, IPAddress.Loopback, 0, _appCts.Token);
                        _lanApiAccessible = false;
                    }
                    catch (Exception fallbackEx)
                    {
                        _lanApiAccessible = false;
                        runner.AppendLog($"[WinkVPN] 遥控接口回退启动失败: {fallbackEx.Message}");
                    }
                }
            }

            _ = _controller.WatchConsoleLoopAsync(_appCts.Token);

            if (!noTray)
            {
                _instancePipe = new SingleInstancePipe();
                _instancePipe.StartListening(() => Dispatcher.InvokeAsync(ShowMainWindow));
            }

            var initialStatus = await Task.Run(() => _controller.GetStatus());
            var vm = new MainViewModel(_controller, initialStatus);
            _mainWindow = new MainWindow(
                vm,
                getListeningPort: () => _apiServer?.ListeningPort ?? settings.HttpPort,
                isLanAccessible: () => _lanApiAccessible,
                requestExit: RequestExit,
                onStatusPolled: UpdateTrayTooltip);
            MainWindow = _mainWindow;

            if (!noTray)
            {
                _tray = new TrayController(
                    onOpenWindow: () => Dispatcher.InvokeAsync(ShowMainWindow),
                    onToggleBoost: () => Dispatcher.InvokeAsync(ToggleBoostFromTray),
                    isBoosting: () => _controller.Runner.IsRunning,
                    isAutoStart: () => _mainWindow?.ViewModel.Status.AutoStart ?? false,
                    onToggleAutoStart: () => Dispatcher.InvokeAsync(ToggleAutoStartFromTray),
                    onExit: () => Dispatcher.InvokeAsync(RequestExit));

                UpdateTrayTooltip(_controller.Runner.IsRunning, settings.SelectedTag);
            }

            if (!startMinimized)
            {
                _mainWindow.Show();
                if (!string.IsNullOrEmpty(coreWarn))
                    vm.ShowToast(coreWarn);
            }
        }
        catch (Exception ex)
        {
            AppendCrashLog("Startup failure", ex);
            System.Windows.MessageBox.Show(
                $"WinkVPN 启动失败：{ex.Message}",
                "WinkVPN",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private static (string SingBoxPath, string? Warning) EnsureCoreSafe(string dataDir)
    {
        try
        {
            return CoreAssetsExtractor.EnsureCore(dataDir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var existing = Path.Combine(dataDir, "bin", "sing-box.exe");
            if (File.Exists(existing))
                return (existing, "检测到旧内核文件被占用，暂沿用现有内核；若异常请重启电脑或结束残留 sing-box.exe");
            throw;
        }
    }

    private static string? ExtractArgValue(string[] args, string flag)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals(flag, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(args[i + 1]))
                return args[i + 1].Trim();
        }
        return null;
    }

    private void ShowMainWindow() => _mainWindow?.RestoreFromTray();

    private void UpdateTrayTooltip(bool running, string selectedTag)
    {
        if (_tray is null) return;
        var text = running
            ? (string.IsNullOrEmpty(selectedTag) ? "WinkVPN - 加速运行中" : $"WinkVPN - 加速中: {selectedTag}")
            : "WinkVPN - 未加速";
        Dispatcher.InvokeAsync(() => _tray?.UpdateTooltip(text));
    }

    private async void ToggleBoostFromTray()
    {
        if (_mainWindow is null) return;
        var (ok, message) = await _mainWindow.ViewModel.ToggleBoostAsync();
        if (!ok && !_mainWindow.IsVisible && !string.IsNullOrEmpty(message))
            _tray?.ShowBalloon("WinkVPN 加速操作失败", message, System.Windows.Forms.ToolTipIcon.Warning);
    }

    private async void ToggleAutoStartFromTray()
    {
        if (_controller is null || _mainWindow is null) return;
        try
        {
            var next = !_mainWindow.ViewModel.Status.AutoStart;
            await Task.Run(() => _controller.SetAutoStart(next));
            await _mainWindow.ViewModel.RefreshStatusAsync();
            var msg = next ? "已开启开机静默自启" : "已关闭开机自启";
            _mainWindow.ViewModel.ShowToast(msg);
            if (!_mainWindow.IsVisible)
                _tray?.ShowBalloon("WinkVPN", msg, System.Windows.Forms.ToolTipIcon.Info);
        }
        catch (Exception ex)
        {
            _mainWindow.ViewModel.ShowToast(ex.Message);
            if (!_mainWindow.IsVisible)
                _tray?.ShowBalloon("WinkVPN 自启设置失败", ex.Message, System.Windows.Forms.ToolTipIcon.Warning);
        }
    }

    private async void RequestExit()
    {
        if (Interlocked.Exchange(ref _exiting, 1) != 0) return;

        try
        {
            _mainWindow?.AllowCloseAndShutdown();
            _mainWindow?.Hide();
            await _appCts.CancelAsync();

            if (_controller is not null)
                await _controller.ShutdownAsync();
            if (_apiServer is not null)
                await _apiServer.DisposeAsync();
        }
        catch (Exception ex)
        {
            AppendCrashLog("Shutdown error", ex);
        }
        finally
        {
            ThemeManager.Shutdown();
            _gateway?.Dispose();
            _tray?.Dispose();
            _instancePipe?.Dispose();
            _appCts.Dispose();
            Shutdown(0);
        }
    }

    private void PerformSyncShutdown()
    {
        if (Interlocked.Exchange(ref _exiting, 1) != 0) return;
        try
        {
            _appCts.Cancel();
            // Bounded 5s wait so Windows logoff/shutdown never hangs if an async lock is held.
            Task.Run(async () =>
            {
                if (_controller is not null)
                    await _controller.ShutdownAsync().ConfigureAwait(false);
                if (_apiServer is not null)
                    await _apiServer.DisposeAsync().ConfigureAwait(false);
            }).Wait(TimeSpan.FromSeconds(5));
        }
        catch (Exception ex)
        {
            AppendCrashLog("SessionEnding shutdown error", ex);
        }
        finally
        {
            ThemeManager.Shutdown();
            _gateway?.Dispose();
            _tray?.Dispose();
            _instancePipe?.Dispose();
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppendCrashLog("UI unhandled exception", e.Exception);
        _mainWindow?.ViewModel.ShowToast($"界面异常：{e.Exception.Message}");
        e.Handled = true;
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
            AppendCrashLog("Domain unhandled exception", ex);
        if (e.IsTerminating)
            PerformSyncShutdown();
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        AppendCrashLog("Unobserved task exception", e.Exception);
        e.SetObserved();
    }

    private void AppendCrashLog(string context, Exception ex)
    {
        try
        {
            var dir = _store?.DataDir ?? SettingsStore.DefaultDataDir();
            Directory.CreateDirectory(dir);
            var logPath = Path.Combine(dir, "winkvpn.log");
            File.AppendAllText(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {context}: {ex}{Environment.NewLine}");
        }
        catch { }
    }
}
