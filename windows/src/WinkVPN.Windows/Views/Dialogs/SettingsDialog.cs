using System.Windows;
using System.Windows.Controls;
using WinkVPN.Core.Models;
using WinkVPN.Core.Server;
using WinkVPN.Windows.Controls;
using WinkVPN.Windows.ViewModels;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using MessageBox = System.Windows.MessageBox;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;

namespace WinkVPN.Windows.Views.Dialogs;

public sealed class SettingsDialog : DialogWindow
{
    private readonly MainViewModel _vm;
    private readonly PasswordBox _subUrlBox;
    private readonly TextBlock _subInfoText;
    private readonly Button _importSubBtn;
    private readonly ComboBox _modeBox;
    private readonly TextBox _ipBox;
    private readonly Button _scanBtn;
    private readonly StackPanel _devicesPanel;
    private readonly ComboBox _gameBox;
    private readonly StackPanel _routingPanel;
    private readonly ComboBox _presetBox;
    private readonly CheckBox _splitCheck;
    private readonly ComboBox _downloadTagBox;
    private readonly CheckBox _failoverCheck;
    private readonly TextBlock _gameTipText;
    private readonly TextBlock _modeTipText;
    private readonly Button _saveGwBtn;
    private readonly CheckBox _onConnectCheck;
    private readonly CheckBox _stopIdleCheck;
    private readonly Button _saveAutoBtn;
    private readonly CheckBox _autoStartCheck;

    private readonly string _initialIp;
    private readonly string _initialMac;
    private string _pickedIp = "";
    private string _pickedMac = "";
    private bool _pickedDevice;

    private sealed record ChoiceItem(string Key, string Label)
    {
        public override string ToString() => Label;
    }

    public SettingsDialog(MainViewModel vm, Action openLogs, Action requestExit, bool focusIp = false)
        : base("设置", $"v{vm.AppVersion}", width: 580, maxHeight: 740, toastSource: vm)
    {
        _vm = vm;
        var st = vm.Status;
        var settings = vm.Controller.Store.GetSnapshot().Settings;
        _initialIp = settings.CustomSwitchIp ?? "";
        _initialMac = settings.ConsoleMac ?? "";
        var editable = !st.Running;

        // 1. Subscription
        BodyPanel.Children.Add(MakeSectionHeader("订阅管理", topMargin: 0));
        var subCard = new StackPanel();
        _subInfoText = MakeHint(FormatSubInfo(st), topMargin: 0, bottomMargin: 8);
        subCard.Children.Add(_subInfoText);

        var subRow = new Grid();
        subRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        subRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _subUrlBox = new PasswordBox
        {
            IsEnabled = editable,
            ToolTip = "粘贴 Clash / Mihomo YAML 或 sing-box JSON 订阅链接；留空点击将刷新已保存的订阅",
        };
        _subUrlBox.SetResourceReference(StyleProperty, "ModernPasswordBox");
        PlaceholderHelper.SetPlaceholder(_subUrlBox, st.HasSubscription ? "留空刷新已保存订阅，或粘贴新链接" : "粘贴 Clash 或 sing-box 订阅链接");
        subRow.Children.Add(_subUrlBox);

        _importSubBtn = MakeButton(st.HasSubscription ? "导入 / 刷新" : "导入订阅", "PrimaryButton", leftMargin: 8);
        _importSubBtn.IsEnabled = editable;
        _importSubBtn.Click += async (_, _) => await OnImportSubAsync();
        Grid.SetColumn(_importSubBtn, 1);
        subRow.Children.Add(_importSubBtn);

        subCard.Children.Add(subRow);
        if (!editable)
            subCard.Children.Add(MakeHint("加速运行期间暂不允许修改订阅与网关配置，请先停止加速后再调整。", topMargin: 6, bottomMargin: 0));
        BodyPanel.Children.Add(MakeCard(subCard));

        // 2. Gateway settings
        BodyPanel.Children.Add(MakeSectionHeader("网关与分流设置", topMargin: 6));
        var gwCard = new StackPanel();

        _modeBox = MakeCombo([
            new ChoiceItem(WinkModes.ConsoleOnly, "主机网关 · 仅加速主机"),
            new ChoiceItem(WinkModes.DownloadProxy, "轻量下载 · HTTP 代理"),
            new ChoiceItem(WinkModes.GlobalRule, "全局分流（含电脑）"),
        ], st.Mode);
        _modeBox.IsEnabled = editable;
        _modeBox.SelectionChanged += (_, _) => UpdateDynamicTips();
        gwCard.Children.Add(MakeLabeledRow("接入模式", _modeBox));

        var ipRow = new Grid();
        ipRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ipRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _ipBox = new TextBox { Text = _initialIp, IsEnabled = editable };
        _ipBox.SetResourceReference(StyleProperty, "ModernTextBox");
        PlaceholderHelper.SetPlaceholder(_ipBox, string.IsNullOrEmpty(st.Net.SuggestedNsIp) ? "例如 192.168.1.210" : $"留空使用建议值 {st.Net.SuggestedNsIp}");
        ipRow.Children.Add(_ipBox);

        _scanBtn = MakeButton("查找局域网设备", "GhostButton", leftMargin: 8);
        _scanBtn.IsEnabled = editable;
        _scanBtn.Click += async (_, _) => await OnDiscoverDevicesAsync();
        Grid.SetColumn(_scanBtn, 1);
        ipRow.Children.Add(_scanBtn);
        gwCard.Children.Add(MakeLabeledRow("主机 IPv4", ipRow));

        _devicesPanel = new StackPanel { Margin = new Thickness(120, 0, 0, 8), Visibility = Visibility.Collapsed };
        gwCard.Children.Add(_devicesPanel);

        var gameItems = MainViewModel.GamePresets.Select(kv => new ChoiceItem(kv.Key, kv.Value.Label)).ToList();
        _gameBox = MakeCombo(gameItems, st.Game ?? "");
        _gameBox.IsEnabled = editable;
        _gameBox.SelectionChanged += (_, _) => OnGameChanged();
        gwCard.Children.Add(MakeLabeledRow("使用场景", _gameBox));

        _routingPanel = new StackPanel();
        var presetItems = MainViewModel.PresetLabels.Select(kv => new ChoiceItem(kv.Key, kv.Value)).ToList();
        _presetBox = MakeCombo(presetItems, string.IsNullOrEmpty(st.ScenePreset) ? "balanced" : st.ScenePreset);
        _presetBox.IsEnabled = editable;
        _presetBox.SelectionChanged += (_, _) => UpdateDynamicTips();
        _routingPanel.Children.Add(MakeLabeledRow("分流策略", _presetBox));

        _splitCheck = new CheckBox
        {
            Content = "下载与联机分流（任天堂内容域名走独立下载线路）",
            IsChecked = st.SplitDownload,
            IsEnabled = editable,
            Margin = new Thickness(120, 2, 0, 8),
        };
        _splitCheck.SetResourceReference(StyleProperty, "ModernCheckBox");
        _splitCheck.Checked += (_, _) => UpdateDynamicTips();
        _splitCheck.Unchecked += (_, _) => UpdateDynamicTips();
        _routingPanel.Children.Add(_splitCheck);

        _downloadTagBox = new ComboBox { IsEnabled = editable };
        _downloadTagBox.SetResourceReference(StyleProperty, "ModernComboBox");
        foreach (var n in st.Nodes) _downloadTagBox.Items.Add(n.Tag);
        if (!string.IsNullOrEmpty(st.DownloadTag) && _downloadTagBox.Items.Contains(st.DownloadTag))
            _downloadTagBox.SelectedItem = st.DownloadTag;
        else if (_downloadTagBox.Items.Count > 0)
            _downloadTagBox.SelectedIndex = 0;
        _routingPanel.Children.Add(MakeLabeledRow("下载线路", _downloadTagBox));

        _failoverCheck = new CheckBox
        {
            Content = "异常时自动切换同地区稳定备选",
            IsChecked = st.AutoFailover,
            IsEnabled = editable,
            Margin = new Thickness(120, 2, 0, 4),
        };
        _failoverCheck.SetResourceReference(StyleProperty, "ModernCheckBox");
        _routingPanel.Children.Add(_failoverCheck);
        _routingPanel.Children.Add(MakeHint("连续 3 次 UDP 异常时仅切至近 10 分钟实测稳定的同地区备选；联机游戏预设、严格联机或主机 UDP 活跃时锁定原线。", topMargin: 0, bottomMargin: 6));
        gwCard.Children.Add(_routingPanel);

        _gameTipText = MakeHint("", topMargin: 2, bottomMargin: 4);
        _modeTipText = MakeHint("", topMargin: 0, bottomMargin: 8);
        gwCard.Children.Add(_gameTipText);
        gwCard.Children.Add(_modeTipText);

        _saveGwBtn = MakeButton("保存网关设置", "PrimaryButton");
        _saveGwBtn.HorizontalAlignment = HorizontalAlignment.Right;
        _saveGwBtn.IsEnabled = editable;
        _saveGwBtn.Click += async (_, _) => await OnSaveGatewayAsync();
        gwCard.Children.Add(_saveGwBtn);
        BodyPanel.Children.Add(MakeCard(gwCard));

        // 3. Automation
        BodyPanel.Children.Add(MakeSectionHeader("Switch 自动化", topMargin: 6));
        var autoCard = new StackPanel();
        _onConnectCheck = new CheckBox
        {
            Content = "主机上线时自动启动加速（需先在上方绑定主机设备，全局模式暂停）",
            IsChecked = st.Automation.OnConnect,
            Margin = new Thickness(0, 0, 0, 8),
        };
        _onConnectCheck.SetResourceReference(StyleProperty, "ModernCheckBox");
        autoCard.Children.Add(_onConnectCheck);

        _stopIdleCheck = new CheckBox
        {
            Content = "主机空闲 10 分钟后自动停止（停止前倒计时 60 秒，联机活跃不触发）",
            IsChecked = st.Automation.StopIdle,
            Margin = new Thickness(0, 0, 0, 8),
        };
        _stopIdleCheck.SetResourceReference(StyleProperty, "ModernCheckBox");
        autoCard.Children.Add(_stopIdleCheck);

        _saveAutoBtn = MakeButton("保存自动化设置", "GhostButton");
        _saveAutoBtn.HorizontalAlignment = HorizontalAlignment.Right;
        _saveAutoBtn.Click += async (_, _) => await OnSaveAutomationAsync();
        autoCard.Children.Add(_saveAutoBtn);
        BodyPanel.Children.Add(MakeCard(autoCard));

        // 4. Windows System
        BodyPanel.Children.Add(MakeSectionHeader("Windows 系统", topMargin: 6));
        var sysCard = new StackPanel();
        _autoStartCheck = new CheckBox
        {
            Content = "开机静默自启（登录后驻留系统托盘，不自动开启加速）",
            IsChecked = st.AutoStart,
            Margin = new Thickness(0, 0, 0, 12),
        };
        _autoStartCheck.SetResourceReference(StyleProperty, "ModernCheckBox");
        _autoStartCheck.Click += async (_, _) => await OnToggleAutoStartAsync();
        sysCard.Children.Add(_autoStartCheck);

        var sysButtons = new WrapPanel { Orientation = Orientation.Horizontal };
        if (!st.Net.IsAdmin)
        {
            var adminBtn = MakeButton("以管理员身份重启", "PrimaryButton");
            adminBtn.Margin = new Thickness(0, 0, 8, 6);
            adminBtn.Click += (_, _) =>
            {
                try { _vm.Controller.ElevateAndRestart(); }
                catch (Exception ex) { _vm.ShowToast(ex.Message); }
            };
            sysButtons.Children.Add(adminBtn);
        }

        var logsBtn = MakeButton("查看运行日志", "GhostButton");
        logsBtn.Margin = new Thickness(0, 0, 8, 6);
        logsBtn.Click += (_, _) => { Close(); openLogs(); };
        sysButtons.Children.Add(logsBtn);

        var exitBtn = MakeButton("退出后台", "DangerButton");
        exitBtn.Margin = new Thickness(0, 0, 0, 6);
        exitBtn.Click += (_, _) =>
        {
            var confirm = MessageBox.Show(
                this,
                "确定要退出 WinkVPN 后台并清理当前加速网络吗？",
                "退出 WinkVPN",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirm == MessageBoxResult.Yes)
            {
                Close();
                requestExit();
            }
        };
        sysButtons.Children.Add(exitBtn);

        sysCard.Children.Add(sysButtons);
        BodyPanel.Children.Add(MakeCard(sysCard, bottomMargin: 0));

        UpdateDynamicTips();

        if (focusIp && _ipBox.IsEnabled)
        {
            Loaded += (_, _) =>
            {
                _ipBox.Focus();
                _ipBox.SelectAll();
            };
        }
    }

    private static ComboBox MakeCombo(List<ChoiceItem> items, string selectedKey)
    {
        var cb = new ComboBox { ItemsSource = items };
        cb.SetResourceReference(StyleProperty, "ModernComboBox");
        cb.SelectedItem = items.FirstOrDefault(i => i.Key == selectedKey) ?? items.FirstOrDefault();
        return cb;
    }

    private static string FormatSubInfo(StatusResponse st) =>
        st.HasSubscription
            ? $"已导入 {st.Nodes.Count} 条线路 · 格式 {(st.SubFormat ?? "unknown").ToUpperInvariant()} · 更新于 {st.LastUpdated ?? "—"}"
            : "尚未导入订阅，请粘贴 Clash / Mihomo YAML 或 sing-box JSON 订阅链接。";

    private void OnGameChanged()
    {
        if (_gameBox.SelectedItem is not ChoiceItem item) return;
        if (MainViewModel.GamePresets.TryGetValue(item.Key, out var info))
        {
            foreach (ChoiceItem p in _presetBox.ItemsSource)
            {
                if (p.Key == info.DefaultPreset)
                {
                    _presetBox.SelectedItem = p;
                    break;
                }
            }
        }
        UpdateDynamicTips();
    }

    private void UpdateDynamicTips()
    {
        var mode = (_modeBox.SelectedItem as ChoiceItem)?.Key ?? WinkModes.ConsoleOnly;
        var preset = (_presetBox.SelectedItem as ChoiceItem)?.Key ?? "balanced";
        var game = (_gameBox.SelectedItem as ChoiceItem)?.Key ?? "";
        var isDownload = mode == WinkModes.DownloadProxy;

        _routingPanel.Visibility = isDownload ? Visibility.Collapsed : Visibility.Visible;
        _downloadTagBox.IsEnabled = !_vm.IsBoosting && !isDownload && _splitCheck.IsChecked == true && preset != "global";

        _gameTipText.Text = MainViewModel.GamePresets.TryGetValue(game, out var g) ? $"场景说明：{g.Tip}" : "";
        _modeTipText.Text = mode switch
        {
            WinkModes.DownloadProxy => "轻量下载模式：不建虚拟网卡，无需管理员权限，仅加速 Switch HTTP 代理下载。",
            WinkModes.GlobalRule => "全局分流模式：除 Switch 外也会接管本机流量，关闭主机加速前请勿强制断网。",
            _ => "主机网关模式：仅将指定 Switch IP 的公网流量转发到代理，本机默认直连不受影响。",
        };
    }

    private async Task OnImportSubAsync()
    {
        _importSubBtn.IsEnabled = false;
        _subUrlBox.IsEnabled = false;
        _importSubBtn.Content = "导入中…";
        try
        {
            var url = _subUrlBox.Password.Trim();
            var updated = await _vm.Controller.UpdateSubscriptionAsync(url);
            _subUrlBox.Clear();
            _subInfoText.Text = FormatSubInfo(updated);

            _downloadTagBox.Items.Clear();
            foreach (var n in updated.Nodes) _downloadTagBox.Items.Add(n.Tag);
            if (!string.IsNullOrEmpty(updated.DownloadTag) && _downloadTagBox.Items.Contains(updated.DownloadTag))
                _downloadTagBox.SelectedItem = updated.DownloadTag;
            else if (_downloadTagBox.Items.Count > 0)
                _downloadTagBox.SelectedIndex = 0;

            _vm.ApplyStatus(updated);
            _vm.ShowToast($"订阅导入成功，共 {updated.Nodes.Count} 条线路");
        }
        catch (Exception ex)
        {
            _vm.ShowToast(ex.Message);
        }
        finally
        {
            _importSubBtn.Content = "导入 / 刷新";
            _importSubBtn.IsEnabled = !_vm.IsBoosting;
            _subUrlBox.IsEnabled = !_vm.IsBoosting;
        }
    }

    private async Task OnDiscoverDevicesAsync()
    {
        _scanBtn.IsEnabled = false;
        _scanBtn.Content = "扫描中…";
        _devicesPanel.Children.Clear();
        _devicesPanel.Visibility = Visibility.Visible;
        _devicesPanel.Children.Add(MakeHint("正在读取局域网邻居缓存…", topMargin: 2));
        try
        {
            var devices = await Task.Run(() => _vm.Controller.GetLanDevices());
            _devicesPanel.Children.Clear();
            if (devices.Count == 0)
            {
                _devicesPanel.Children.Add(MakeHint("未在当前网卡邻居缓存中发现其他设备，请在 Switch 上点一次「测试连接」后重试，或直接手动输入 IP。", topMargin: 2));
                return;
            }

            foreach (var dev in devices)
            {
                var badges = new List<string>();
                if (dev.IsNintendo) badges.Add("Nintendo");
                else if (!string.IsNullOrEmpty(dev.Vendor)) badges.Add(dev.Vendor);
                if (dev.Remembered) badges.Add("已绑定");
                if (dev.Recent) badges.Add("近期活跃");
                var suffix = badges.Count > 0 ? $" · {string.Join(" / ", badges)}" : "";

                var btn = MakeButton($"{dev.Ip}  ({dev.Mac}){suffix}", dev.Selected ? "PrimaryButton" : "GhostButton");
                btn.HorizontalContentAlignment = HorizontalAlignment.Left;
                btn.Margin = new Thickness(0, 0, 0, 5);
                btn.Click += (_, _) =>
                {
                    _pickedIp = dev.Ip;
                    _pickedMac = dev.Mac;
                    _pickedDevice = true;
                    _ipBox.Text = dev.Ip;
                    _vm.ShowToast($"已选中 {dev.Ip} ({dev.Mac})，请点击「保存网关设置」生效");
                };
                _devicesPanel.Children.Add(btn);
            }
        }
        catch (Exception ex)
        {
            _devicesPanel.Children.Clear();
            _devicesPanel.Children.Add(MakeHint(ex.Message, topMargin: 2));
        }
        finally
        {
            _scanBtn.Content = "查找局域网设备";
            _scanBtn.IsEnabled = !_vm.IsBoosting;
        }
    }

    private async Task OnSaveGatewayAsync()
    {
        _saveGwBtn.IsEnabled = false;
        try
        {
            var mode = (_modeBox.SelectedItem as ChoiceItem)?.Key ?? WinkModes.ConsoleOnly;
            var game = (_gameBox.SelectedItem as ChoiceItem)?.Key ?? "";
            var preset = (_presetBox.SelectedItem as ChoiceItem)?.Key ?? "balanced";
            var ipText = _ipBox.Text.Trim();

            // Only re-verify IP / MAC when the user actually changed the IP or picked a device
            // (avoids 409 failures when editing mode/preset/game while a bound Switch is asleep).
            var ipChanged = !string.Equals(ipText, _initialIp, StringComparison.Ordinal);
            var pickedMatch = _pickedDevice && string.Equals(ipText, _pickedIp, StringComparison.Ordinal);
            var macChanged = pickedMatch && !string.Equals(_pickedMac, _initialMac, StringComparison.OrdinalIgnoreCase);
            var updateConsoleIdentity = !_vm.IsBoosting && (ipChanged || macChanged);

            var req = new SettingsUpdateRequest
            {
                Mode = _vm.IsBoosting ? null : mode,
                HasCustomSwitchIp = updateConsoleIdentity,
                CustomSwitchIp = updateConsoleIdentity ? ipText : null,
                ConsoleMac = updateConsoleIdentity ? (pickedMatch ? _pickedMac : "") : null,
                HasGame = true,
                Game = game,
                ScenePreset = preset,
                SplitDownload = _splitCheck.IsChecked == true,
                HasDownloadTag = true,
                DownloadTag = _downloadTagBox.SelectedItem as string ?? "",
                AutoFailover = _failoverCheck.IsChecked == true,
            };

            var updated = await _vm.Controller.UpdateSettingsAsync(req, isLocal: true);
            _vm.ApplyStatus(updated);
            _vm.ShowToast("网关与分流设置已保存");
            Close();
        }
        catch (Exception ex)
        {
            _vm.ShowToast(ex.Message);
        }
        finally
        {
            _saveGwBtn.IsEnabled = !_vm.IsBoosting;
        }
    }

    private async Task OnSaveAutomationAsync()
    {
        _saveAutoBtn.IsEnabled = false;
        try
        {
            var updated = await _vm.Controller.ConfigureAutomationAsync(new AutomationSettings
            {
                OnConnect = _onConnectCheck.IsChecked == true,
                StopIdle = _stopIdleCheck.IsChecked == true,
            }, isLocal: true);
            _vm.ApplyStatus(updated);
            _vm.ShowToast("自动化设置已保存");
        }
        catch (Exception ex)
        {
            _vm.ShowToast(ex.Message);
        }
        finally
        {
            _saveAutoBtn.IsEnabled = true;
        }
    }

    private async Task OnToggleAutoStartAsync()
    {
        var desired = _autoStartCheck.IsChecked == true;
        _autoStartCheck.IsEnabled = false;
        try
        {
            var updated = await Task.Run(() => _vm.Controller.SetAutoStart(desired));
            _vm.ApplyStatus(updated);
            _vm.ShowToast(desired ? "已开启开机静默自启" : "已关闭开机自启");
        }
        catch (Exception ex)
        {
            _autoStartCheck.IsChecked = !desired;
            _vm.ShowToast(ex.Message);
        }
        finally
        {
            _autoStartCheck.IsEnabled = true;
        }
    }
}
