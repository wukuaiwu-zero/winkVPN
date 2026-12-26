using System.Windows;
using System.Windows.Controls;
using WinkVPN.Windows.Controls;
using WinkVPN.Windows.Platform;
using WinkVPN.Windows.ViewModels;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;

namespace WinkVPN.Windows.Views.Dialogs;

public sealed class RemoteDialog : DialogWindow
{
    private readonly MainViewModel _vm;
    private readonly StackPanel _clientsPanel = new();

    public RemoteDialog(MainViewModel vm, int listeningPort, bool isLanAccessible = true)
        : base("手机遥控", "局域网扫码与授权管理", width: 520, maxHeight: 680, toastSource: vm)
    {
        _vm = vm;
        var st = vm.Status;
        var port = listeningPort > 0 ? listeningPort : st.HttpPort;
        var hasIp = !string.IsNullOrEmpty(st.Net.PcIp);
        var url = hasIp ? $"http://{st.Net.PcIp}:{port}" : "";

        var qrStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        if (!isLanAccessible)
        {
            var warn = new TextBlock
            {
                Text = "当前遥控服务因端口冲突仅监听本机回环 (127.0.0.1)，局域网手机暂无法接入。请释放端口后重启程序。",
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 8),
            };
            warn.SetResourceReference(TextBlock.ForegroundProperty, "WarnBrush");
            qrStack.Children.Add(warn);
        }
        else if (hasIp)
        {
            qrStack.Children.Add(new QrCodeControl
            {
                Width = 210,
                Height = 210,
                ContentText = url,
                Margin = new Thickness(0, 4, 0, 12),
            });

            var addrText = new TextBlock
            {
                Text = url,
                FontSize = 15,
                FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 8),
            };
            addrText.SetResourceReference(TextBlock.FontFamilyProperty, "MonoFont");
            addrText.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
            qrStack.Children.Add(addrText);

            var copyRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            var copyUrlBtn = MakeButton("复制遥控地址", "GhostButton");
            copyUrlBtn.Click += (_, _) =>
            {
                _vm.ShowToast(UiClipboard.TryCopy(url) ? "已复制手机遥控地址" : "剪贴板被占用，请重试");
            };
            copyRow.Children.Add(copyUrlBtn);

            if (!string.IsNullOrEmpty(st.Net.Mac))
            {
                var copyMacBtn = MakeButton($"复制网卡 MAC ({st.Net.Mac})", "GhostButton", leftMargin: 8);
                copyMacBtn.Click += (_, _) =>
                {
                    _vm.ShowToast(UiClipboard.TryCopy(st.Net.Mac) ? "已复制电脑网卡 MAC（可用于 Android WOL 唤醒）" : "剪贴板被占用，请重试");
                };
                copyRow.Children.Add(copyMacBtn);
            }
            qrStack.Children.Add(copyRow);
        }
        else
        {
            qrStack.Children.Add(MakeHint("当前未检测到局域网 IP，请先连接路由器局域网。", topMargin: 8, bottomMargin: 8));
        }

        BodyPanel.Children.Add(MakeCard(qrStack));
        BodyPanel.Children.Add(MakeHint("手机连同一家庭 Wi-Fi 扫码打开，或在 Android App 中填入上方 IP、端口与 MAC。核对手机 IP 后点击允许，已授权设备可切换线路并控制电源，仅限可信家庭网络使用。", topMargin: 0, bottomMargin: 10));

        BodyPanel.Children.Add(MakeSectionHeader("授权设备", topMargin: 2));
        BodyPanel.Children.Add(MakeCard(_clientsPanel, bottomMargin: 0));

        var refreshBtn = MakeButton("刷新授权状态", "GhostButton");
        refreshBtn.Click += (_, _) => RefreshClients();
        AddFooterButton(refreshBtn);

        // Live auto-refresh when a phone scans QR code and hits /api/status (SetPendingRemoteIp).
        _vm.Controller.StateChanged += OnControllerStateChanged;
        Closed += (_, _) => _vm.Controller.StateChanged -= OnControllerStateChanged;

        RefreshClients();
    }

    private void OnControllerStateChanged() => Dispatcher.InvokeAsync(RefreshClients);

    private void RefreshClients()
    {
        _clientsPanel.Children.Clear();
        var state = _vm.Controller.GetRemoteAccess();

        if (!string.IsNullOrEmpty(state.Pending))
        {
            var pendingGrid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            pendingGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            pendingGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var pendingText = new TextBlock
            {
                Text = $"待确认手机请求：{state.Pending}",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
            };
            pendingText.SetResourceReference(TextBlock.ForegroundProperty, "WarnBrush");
            pendingGrid.Children.Add(pendingText);

            var approveBtn = MakeButton("允许此地址", "PrimaryButton", leftMargin: 8);
            approveBtn.Click += (_, _) =>
            {
                try
                {
                    _vm.Controller.UpdateRemoteAccess(approve: state.Pending, revoke: null);
                    _vm.ShowToast($"已允许 {state.Pending} 遥控本机");
                    RefreshClients();
                }
                catch (Exception ex) { _vm.ShowToast(ex.Message); }
            };
            Grid.SetColumn(approveBtn, 1);
            pendingGrid.Children.Add(approveBtn);
            _clientsPanel.Children.Add(pendingGrid);
        }

        if (state.Trusted.Count == 0)
        {
            _clientsPanel.Children.Add(MakeHint("暂无已授权手机 IP。用手机访问一次上方地址后，这里会自动出现待确认请求。", topMargin: 0, bottomMargin: 0));
            return;
        }

        foreach (var ip in state.Trusted)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var ipText = new TextBlock
            {
                Text = ip,
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
            };
            ipText.SetResourceReference(TextBlock.FontFamilyProperty, "MonoFont");
            ipText.SetResourceReference(TextBlock.ForegroundProperty, "InkBrush");
            row.Children.Add(ipText);

            var revokeBtn = MakeButton("撤销", "DangerButton", leftMargin: 8);
            revokeBtn.Padding = new Thickness(10, 4, 10, 4);
            revokeBtn.Click += (_, _) =>
            {
                try
                {
                    _vm.Controller.UpdateRemoteAccess(approve: null, revoke: ip);
                    _vm.ShowToast($"已撤销 {ip} 的遥控权限");
                    RefreshClients();
                }
                catch (Exception ex) { _vm.ShowToast(ex.Message); }
            };
            Grid.SetColumn(revokeBtn, 1);
            row.Children.Add(revokeBtn);
            _clientsPanel.Children.Add(row);
        }
    }
}
