using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WinkVPN.Core.Models;
using WinkVPN.Windows.Platform;
using WinkVPN.Windows.Themes;
using WinkVPN.Windows.ViewModels;
using WinkVPN.Windows.Views.Dialogs;
using Button = System.Windows.Controls.Button;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace WinkVPN.Windows;

public partial class MainWindow : Window
{
    private const int SM_CXSIZEFRAME = 32;
    private const int SM_CXPADDEDBORDER = 92;

    private static readonly TimeSpan ActivePollInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan IdlePollInterval = TimeSpan.FromSeconds(3);

    private readonly MainViewModel _vm;
    private readonly Func<int> _getListeningPort;
    private readonly Func<bool> _isLanAccessible;
    private readonly Action _requestExit;
    private readonly Action<bool, string> _onStatusPolled;
    private readonly DispatcherTimer _pollTimer;
    private bool _suppressDownloadSync;
    private bool _allowExit;
    private bool _isPolling;
    private bool _pollQueued;

    public MainViewModel ViewModel => _vm;

    public MainWindow(
        MainViewModel vm,
        Func<int> getListeningPort,
        Func<bool> isLanAccessible,
        Action requestExit,
        Action<bool, string> onStatusPolled)
    {
        _vm = vm;
        _getListeningPort = getListeningPort;
        _isLanAccessible = isLanAccessible;
        _requestExit = requestExit;
        _onStatusPolled = onStatusPolled;

        InitializeComponent();

        // Clamp initial window size to screen work area on 1080p@150% / 768p laptops.
        var wa = SystemParameters.WorkArea;
        if (wa.Height > 300) Height = Math.Min(Height, wa.Height - 32);
        if (wa.Width > 400) Width = Math.Min(Width, wa.Width - 32);

        DataContext = _vm;

        SourceInitialized += (_, _) =>
        {
            ThemeManager.ApplyWindowDwm(this);
            UpdateMaximizedBounds();
        };
        StateChanged += (_, _) =>
        {
            UpdateMaxRestoreGlyph();
            UpdateMaximizedBounds();
            UpdatePollingState();
        };
        DpiChanged += (_, _) => UpdateMaximizedBounds();
        IsVisibleChanged += (_, _) => UpdatePollingState();
        PreviewKeyDown += OnWindowKeyDown;

        _vm.Controller.StateChanged += OnControllerStateChanged;
        ThemeManager.ThemeChanged += OnThemeChanged;

        _pollTimer = new DispatcherTimer { Interval = ActivePollInterval };
        _pollTimer.Tick += (_, _) => _ = PollAsync();

        SyncDownloadCombo();
        UpdateMaxRestoreGlyph();
        UpdatePollingState();
    }

    public void AllowCloseAndShutdown()
    {
        _allowExit = true;
        _pollTimer.Stop();
        _vm.CancelBatch();
        _vm.Controller.StateChanged -= OnControllerStateChanged;
        ThemeManager.ThemeChanged -= OnThemeChanged;
    }

    public void RestoreFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
        UpdatePollingState();
        _ = PollAsync();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowExit)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnClosing(e);
    }

    private void OnControllerStateChanged()
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (IsVisible && WindowState != WindowState.Minimized)
                _ = PollAsync();
        });
    }

    private void OnThemeChanged(ThemeSpec _)
    {
        Dispatcher.InvokeAsync(() =>
        {
            _vm.ForceRefreshThemeBindings();
            SyncDownloadCombo();
        });
    }

    /// <summary>
    /// Compensates for Windows WindowChrome outward maximize overhang (~7-8 DIPs)
    /// so the titlebar, close button, and borders are never clipped when maximized.
    /// </summary>
    private void UpdateMaximizedBounds()
    {
        if (WindowState == WindowState.Maximized)
        {
            var pad = GetResizeFrameDip();
            WindowRootBorder.Padding = new Thickness(pad);
            WindowRootBorder.BorderThickness = new Thickness(0);
        }
        else
        {
            WindowRootBorder.Padding = new Thickness(0);
            WindowRootBorder.BorderThickness = new Thickness(1);
        }
    }

    private double GetResizeFrameDip()
    {
        try
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                var dpiInfo = VisualTreeHelper.GetDpi(this);
                var dpi = (uint)Math.Max(96, Math.Round(dpiInfo.PixelsPerInchX));
                var px = NativeMethods.GetSystemMetricsForDpi(SM_CXSIZEFRAME, dpi)
                       + NativeMethods.GetSystemMetricsForDpi(SM_CXPADDEDBORDER, dpi);
                if (px > 0) return px / Math.Max(1.0, dpiInfo.DpiScaleX);
            }
        }
        catch { }
        return 7.0;
    }

    private void UpdatePollingState()
    {
        if (_allowExit || !IsVisible || WindowState == WindowState.Minimized)
        {
            if (_pollTimer.IsEnabled) _pollTimer.Stop();
            return;
        }

        var desired = (_vm.IsBoosting || _vm.HasIdleCountdown) ? ActivePollInterval : IdlePollInterval;
        if (_pollTimer.Interval != desired) _pollTimer.Interval = desired;
        if (!_pollTimer.IsEnabled) _pollTimer.Start();
    }

    private async Task PollAsync()
    {
        if (_allowExit) return;
        if (_isPolling)
        {
            _pollQueued = true;
            return;
        }

        _isPolling = true;
        try
        {
            var status = await Task.Run(() => _vm.Controller.GetStatus()).ConfigureAwait(true);
            if (_allowExit) return;

            _vm.ApplyStatus(status);
            SyncDownloadCombo();
            _onStatusPolled(_vm.IsBoosting, status.SelectedTag);
            UpdatePollingState();
        }
        catch { }
        finally
        {
            _isPolling = false;
            if (_pollQueued && !_allowExit && IsVisible && WindowState != WindowState.Minimized)
            {
                _pollQueued = false;
                _ = PollAsync();
            }
        }
    }

    private void SyncDownloadCombo()
    {
        if (LiveDownloadCombo.IsDropDownOpen) return;
        _suppressDownloadSync = true;
        try
        {
            var tag = _vm.SelectedDownloadTag;
            if (!string.IsNullOrEmpty(tag) && LiveDownloadCombo.Items.Contains(tag))
                LiveDownloadCombo.SelectedItem = tag;
            else
                LiveDownloadCombo.SelectedIndex = -1;
        }
        finally
        {
            _suppressDownloadSync = false;
        }
    }

    private void UpdateMaxRestoreGlyph()
    {
        MaxRestoreButton.Content = WindowState == WindowState.Maximized ? "❐" : "□";
    }

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F5)
        {
            _ = PollAsync();
            _vm.ShowToast("状态已刷新");
            e.Handled = true;
        }
        else if (e.Key == Key.OemComma && Keyboard.Modifiers == ModifierKeys.Control)
        {
            OpenSettings(focusIp: false);
            e.Handled = true;
        }
        else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (!_vm.Expanded) _vm.Expanded = true;
            Dispatcher.InvokeAsync(() =>
            {
                SearchBox.Focus();
                SearchBox.SelectAll();
            });
            e.Handled = true;
        }
    }

    // --- Window Chrome Buttons ---

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaxRestoreClick(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnCloseToTrayClick(object sender, RoutedEventArgs e) => Hide();

    private void OnElevateClick(object sender, RoutedEventArgs e)
    {
        try { _vm.Controller.ElevateAndRestart(); }
        catch (Exception ex) { _vm.ShowToast(ex.Message); }
    }

    // --- Hero & Setup Actions ---

    private async void OnToggleBoostClick(object sender, RoutedEventArgs e)
    {
        await _vm.ToggleBoostAsync();
        UpdatePollingState();
    }

    private async void OnSwitchToGatewayClick(object sender, RoutedEventArgs e) =>
        await _vm.SwitchEngineModeAsync(WinkModes.ConsoleOnly);

    private async void OnSwitchToDownloadClick(object sender, RoutedEventArgs e) =>
        await _vm.SwitchEngineModeAsync(WinkModes.DownloadProxy);

    private async void OnCancelIdleClick(object sender, RoutedEventArgs e) =>
        await _vm.CancelIdleCountdownAsync();

    private void OnCopySetupValueClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: KeyValueRow row } && !string.IsNullOrEmpty(row.Value) && row.Value != "—")
        {
            _vm.ShowToast(UiClipboard.TryCopy(row.Value)
                ? $"已复制 {row.Key}：{row.Value}"
                : "剪贴板被占用，请重试");
        }
    }

    private async void OnRouteCheckClick(object sender, RoutedEventArgs e) =>
        await _vm.CheckCurrentRouteAsync();

    private async void OnToggleFavoriteClick(object sender, RoutedEventArgs e) =>
        await _vm.ToggleFavoriteAsync();

    private async void OnLiveDownloadSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressDownloadSync) return;
        if (LiveDownloadCombo.SelectedItem is string tag && !string.IsNullOrEmpty(tag) && tag != _vm.SelectedDownloadTag)
        {
            var ok = await _vm.SelectNodeAsync(tag, download: true);
            if (!ok) SyncDownloadCombo();
        }
    }

    // --- Node Table Actions ---

    private void OnToggleExpandClick(object sender, RoutedEventArgs e) => _vm.Expanded = !_vm.Expanded;
    private void OnSceneDownloadClick(object sender, RoutedEventArgs e) => _vm.Scene = "download";
    private void OnSceneGameClick(object sender, RoutedEventArgs e) => _vm.Scene = "game";
    private async void OnBatchMeasureClick(object sender, RoutedEventArgs e) => await _vm.ToggleBatchMeasureAsync();

    private void OnSortDefaultClick(object sender, RoutedEventArgs e) => _vm.ToggleSort("default");
    private void OnSortQualityClick(object sender, RoutedEventArgs e) => _vm.ToggleSort("quality");
    private void OnSortDelayClick(object sender, RoutedEventArgs e) => _vm.ToggleSort("delay");

    private async void OnTestSingleNodeClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag })
        {
            var node = _vm.Status.Nodes.FirstOrDefault(n => n.Tag == tag);
            if (node is not null) await _vm.ProbeSingleNodeAsync(node);
        }
    }

    private async void OnSelectNodeClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag })
            await _vm.SelectNodeAsync(tag, download: false);
    }

    // --- Modal Dialog Openers ---

    private void OnOpenSettingsClick(object sender, RoutedEventArgs e) => OpenSettings(focusIp: false);
    private void OnEditIpClick(object sender, RoutedEventArgs e) => OpenSettings(focusIp: true);
    private void OnOpenThemesClick(object sender, RoutedEventArgs e) => ShowModal(new ThemeDialog(_vm));
    private void OnOpenRemoteClick(object sender, RoutedEventArgs e) => ShowModal(new RemoteDialog(_vm, _getListeningPort(), _isLanAccessible()));
    private void OnOpenDiagnosisClick(object sender, RoutedEventArgs e) =>
        ShowModal(new DiagnosisDialog(_vm, () => Dispatcher.InvokeAsync(() => OnOpenGuideClick(this, new RoutedEventArgs())), () => Dispatcher.InvokeAsync(OpenLogs)));
    private void OnOpenGuideClick(object sender, RoutedEventArgs e) =>
        ShowModal(new GuideDialog(_vm, () => Dispatcher.InvokeAsync(() => OpenSettings(focusIp: false))));
    private void OnOpenRecommendClick(object sender, RoutedEventArgs e) => ShowModal(new RecommendDialog(_vm));
    private void OnOpenReportsClick(object sender, RoutedEventArgs e) => ShowModal(new ReportsDialog(_vm));

    private void OpenSettings(bool focusIp) =>
        ShowModal(new SettingsDialog(_vm, () => Dispatcher.InvokeAsync(OpenLogs), () => Dispatcher.InvokeAsync(_requestExit), focusIp));

    private void OpenLogs() => ShowModal(new LogsDialog(_vm));

    private void ShowModal(Window dialog)
    {
        dialog.Owner = this;
        dialog.ShowDialog();
        _ = PollAsync();
    }
}
