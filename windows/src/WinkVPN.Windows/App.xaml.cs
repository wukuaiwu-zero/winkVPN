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
    private WinkController? _controller;
    private LocalApiServer? _apiServer;
    private SingleInstancePipe? _instancePipe;
    private TrayController? _tray;
    private MainWindow? _mainWindow;
    private int _exiting;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var startMinimized = e.Args.Any(a =>
            a.Equals("--minimized", StringComparison.OrdinalIgnoreCase)
            || a.Equals("-minimized", StringComparison.OrdinalIgnoreCase));
        var noTray = e.Args.Any(a =>
            a.Equals("--no-tray", StringComparison.OrdinalIgnoreCase));
        var waitPort = e.Args.Any(a =>
            a.Equals("--wait-port", StringComparison.OrdinalIgnoreCase));

        if (waitPort)
        {
            // Relaunched as administrator: wait for the previous non-admin instance to release pipe & HTTP port.
            await SingleInstancePipe.WaitUntilReleasedAsync(TimeSpan.FromSeconds(6));
        }
        else if (!noTray && SingleInstancePipe.TrySignalExistingInstance(showWindow: !startMinimized))
        {
            Shutdown(0);
            return;
        }

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        SessionEnding += (_, _) => PerformSyncShutdown();

        try
        {
            _store = new SettingsStore();
            var settings = _store.Get();

            ThemeManager.Apply(settings.Theme);

            var (corePath, coreWarn) = await Task.Run(() => CoreAssetsExtractor.EnsureCore(_store.DataDir));
            var gateway = new WindowsGatewayManager();
            var supervisor = new WindowsProcessSupervisor();
            var runner = new SingBoxRunner(corePath, _store.DataDir, supervisor);

            if (!string.IsNullOrEmpty(coreWarn))
                runner.AppendLog("[WinkVPN] " + coreWarn);

            // Non-blocking logon task limit check on background thread so startup never stalls on schtasks/COM
            _ = Task.Run(() => gateway.RepairLogonLimit());

            _controller = await Task.Run(() => new WinkController(
                _store,
                runner,
                gateway,
                onState: UpdateTrayTooltip,
                onExit: () => Dispatcher.InvokeAsync(RequestExit)));

            // Start embedded LAN Kestrel HTTP API server for Android App & mobile browser remote
            try
            {
                _apiServer = await LocalApiServer.StartAsync(_controller, IPAddress.Any, settings.HttpPort, _appCts.Token);
                runner.AppendLog($"[WinkVPN] LAN remote API listening on http://0.0.0.0:{_apiServer.ListeningPort}");
            }
            catch (Exception apiEx)
            {
                runner.AppendLog($"[WinkVPN] 局域网遥控接口端口 {settings.HttpPort} 启动失败 ({apiEx.Message})，回退随机本地端口");
                try
                {
                    _apiServer = await LocalApiServer.StartAsync(_controller, IPAddress.Loopback, 0, _appCts.Token);
                }
                catch (Exception fallbackEx)
                {
                    runner.AppendLog($"[WinkVPN] 遥控接口回退启动失败: {fallbackEx.Message}");
                }
            }

            // Start Switch presence & idle auto-stop background loop
            _ = _controller.WatchConsoleLoopAsync(_appCts.Token);

            // Listen for subsequent launches requesting window activation
            if (!noTray)
            {
                _instancePipe = new SingleInstancePipe();
                _instancePipe.StartListening(() => Dispatcher.InvokeAsync(ShowMainWindow));
            }

            var vm = new MainViewModel(_controller);
            _mainWindow = new MainWindow(
                vm,
                getListeningPort: () => _apiServer?.ListeningPort ?? settings.HttpPort,
                requestExit: RequestExit,
                onStatusPolled: UpdateTrayTooltip);
            MainWindow = _mainWindow;

            if (!noTray)
            {
                _tray = new TrayController(
                    onOpenWindow: () => Dispatcher.InvokeAsync(ShowMainWindow),
                    onToggleBoost: () => _controller.ToggleBoost(),
                    isBoosting: () => _controller.Runner.IsRunning,
                    isAutoStart: () => _controller.Gateway.IsAutoStartEnabled(),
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

    private void ShowMainWindow()
    {
        if (_mainWindow is null) return;
        _mainWindow.RestoreFromTray();
    }

    private void UpdateTrayTooltip(bool running, string selectedTag)
    {
        if (_tray is null) return;
        var text = running
            ? (string.IsNullOrEmpty(selectedTag) ? "WinkVPN - 加速运行中" : $"WinkVPN - 加速中: {selectedTag}")
            : "WinkVPN - 未加速";
        Dispatcher.InvokeAsync(() => _tray?.UpdateTooltip(text));
    }

    private void ToggleAutoStartFromTray()
    {
        if (_controller is null) return;
        try
        {
            var next = !_controller.Gateway.IsAutoStartEnabled();
            _controller.SetAutoStart(next);
            _mainWindow?.ViewModel.RefreshStatus();
            _mainWindow?.ViewModel.ShowToast(next ? "已开启开机静默自启" : "已关闭开机自启");
        }
        catch (Exception ex)
        {
            _mainWindow?.ViewModel.ShowToast(ex.Message);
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
            _controller?.ShutdownAsync().GetAwaiter().GetResult();
            _apiServer?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            AppendCrashLog("SessionEnding shutdown error", ex);
        }
        finally
        {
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
