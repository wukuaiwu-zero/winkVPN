using System.Windows;
using System.Windows.Controls;
using WinkVPN.Core.Models;
using WinkVPN.Windows.ViewModels;
using Button = System.Windows.Controls.Button;
using Orientation = System.Windows.Controls.Orientation;

namespace WinkVPN.Windows.Views.Dialogs;

public sealed class DiagnosisDialog : DialogWindow
{
    private readonly MainViewModel _vm;
    private readonly CancellationTokenSource _cts = new();
    private readonly StackPanel _checksPanel = new();
    private readonly StackPanel _diagResultPanel = new();
    private readonly Button _checkBtn;
    private readonly Button _repairBtn;
    private readonly Button _httpBtn;
    private readonly Button _natBtn;
    private readonly TextBlock _httpResultText;
    private readonly TextBlock _udpResultText;
    private readonly StackPanel _healthPanel = new();
    private bool _closed;

    public DiagnosisDialog(MainViewModel vm, Action openGuide, Action openLogs)
        : base("连接诊断", "网络、转发、DNS 与 UDP 探测", width: 580, maxHeight: 740, toastSource: vm)
    {
        _vm = vm;

        // 1. Live checks & conflicts
        BodyPanel.Children.Add(MakeSectionHeader("网络与链路检查", topMargin: 0));
        BodyPanel.Children.Add(MakeCard(_checksPanel));

        // 2. DNS & Firewall active check
        BodyPanel.Children.Add(MakeSectionHeader("DNS 与防火墙核对", topMargin: 4));
        var dfCard = new StackPanel();
        var dfBtns = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        _checkBtn = MakeButton("检查 DNS 和防火墙", "GhostButton");
        _checkBtn.Click += async (_, _) => await RunDiagAsync(repair: false);
        dfBtns.Children.Add(_checkBtn);

        _repairBtn = MakeButton("补充专用网络防火墙规则", "PrimaryButton", leftMargin: 8);
        _repairBtn.Visibility = Visibility.Collapsed;
        _repairBtn.Click += async (_, _) => await RunDiagAsync(repair: true);
        dfBtns.Children.Add(_repairBtn);
        dfCard.Children.Add(dfBtns);
        dfCard.Children.Add(_diagResultPanel);
        BodyPanel.Children.Add(MakeCard(dfCard));

        // 3. Route & UDP Probe (separate HTTP and UDP outputs so neither clobbers the other)
        BodyPanel.Children.Add(MakeSectionHeader("线路与 UDP 探测", topMargin: 4));
        var probeCard = new StackPanel();
        var probeRow = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };

        _httpBtn = MakeButton("检测线路延迟 (HTTP)", "PrimaryButton");
        _httpBtn.Click += async (_, _) => await OnHttpProbeAsync();
        probeRow.Children.Add(_httpBtn);

        _natBtn = MakeButton("检测当前线路 UDP (STUN)", "GhostButton", leftMargin: 8);
        _natBtn.Click += async (_, _) => await OnNatProbeAsync();
        probeRow.Children.Add(_natBtn);
        probeCard.Children.Add(probeRow);

        _httpResultText = MakeHint("HTTP 延迟：点击上方按钮执行检测。", topMargin: 0, bottomMargin: 3);
        _udpResultText = MakeHint("STUN 只验证当前节点的 UDP 响应，实际 NAT 类型以 Switch「测试连接」为准。", topMargin: 0, bottomMargin: 0);
        probeCard.Children.Add(_httpResultText);
        probeCard.Children.Add(_udpResultText);
        BodyPanel.Children.Add(MakeCard(probeCard));

        // 4. Current run health
        BodyPanel.Children.Add(MakeSectionHeader("本次运行状态", topMargin: 4));
        BodyPanel.Children.Add(MakeCard(_healthPanel));

        BodyPanel.Children.Add(MakeHint("登录或加载卡住？请先检查主机时间与网络测试，再换一条能响应 UDP 的线路重开游戏。《舞力全开》可分开检查育碧登录和歌曲播放。", topMargin: 0, bottomMargin: 0));

        var guideBtn = MakeButton("检查配网参数", "GhostButton");
        guideBtn.Click += (_, _) => { Close(); openGuide(); };
        AddFooterButton(guideBtn);

        var logsBtn = MakeButton("运行日志", "GhostButton", leftMargin: 8);
        logsBtn.Click += (_, _) => { Close(); openLogs(); };
        AddFooterButton(logsBtn);

        Closed += (_, _) =>
        {
            _closed = true;
            try { _cts.Cancel(); } catch { }
        };

        RefreshSnapshot();
    }

    private void RefreshSnapshot()
    {
        var st = _vm.Status;
        _checksPanel.Children.Clear();

        if (st.Conflicts is { Count: > 0 })
        {
            foreach (var c in st.Conflicts)
            {
                var line = new TextBlock
                {
                    Text = $"[{(c.Level == "block" ? "阻断" : "提示")}] {c.Reason}{(string.IsNullOrEmpty(c.Advice) ? "" : $" — {c.Advice}")}",
                    FontSize = 12.5,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 6),
                };
                line.SetResourceReference(TextBlock.ForegroundProperty, c.Level == "block" ? "DangerBrush" : "WarnBrush");
                _checksPanel.Children.Add(line);
            }
        }

        AddCheckRow("局域网网卡", st.Link.LanReady ? $"{st.Net.InterfaceName} ({st.Net.PcIp})" : "未就绪", st.Link.LanReady);
        AddCheckRow("主机地址", st.Link.AddressValid ? $"{st.Net.SuggestedNsIp}（合法）" : $"{st.Net.SuggestedNsIp}（请核对子网）", st.Link.AddressValid);
        AddCheckRow("管理员权限", st.Net.IsAdmin ? "管理员" : "普通用户（主机网关需管理员）", st.Net.IsAdmin || st.Mode == WinkModes.DownloadProxy);
        if (st.Mode != WinkModes.DownloadProxy)
        {
            var lanFwd = st.Link.LanForwarding == true ? "已开启" : (st.Link.LanForwarding == false ? "未开启" : "未知");
            AddCheckRow("物理网卡 IPv4 转发", lanFwd, st.Link.LanForwarding == true || !st.Running);
            if (st.Running)
            {
                var tunFwd = st.Link.TunForwarding == true ? "已开启" : "未就绪";
                AddCheckRow("WinkTun 虚拟网卡转发", tunFwd, st.Link.TunForwarding == true);
            }
        }
        AddCheckRow("当前默认路由接口", string.IsNullOrEmpty(st.Link.RouteInterface) ? "未知" : st.Link.RouteInterface, string.IsNullOrEmpty(st.Link.OtherRoute));
        AddCheckRow("主机连接计数", st.Console is { Seen: true } co ? $"活跃 {co.Active}（TCP {co.Tcp} / UDP {co.Udp}）" : "暂未观察到主机连接", st.Console?.Seen == true);

        if (st.Nat is { } nat)
            _udpResultText.Text = $"最近一次 UDP 结果：{nat.NatType} ({nat.Label}) · RTT {nat.RttMs} ms · {nat.Detail}";

        _healthPanel.Children.Clear();
        if (st.Health is { } h)
        {
            AddKv(_healthPanel, "探测方式", h.Source.ToUpperInvariant());
            AddKv(_healthPanel, "链路状态", h.State);
            AddKv(_healthPanel, "最新 / 平均 RTT", $"{h.RttMs} ms / {h.AvgMs} ms");
            AddKv(_healthPanel, "抖动 / 探测丢失", $"{h.JitterMs} ms / {h.LossRate:0.#}%");
        }
        else
        {
            _healthPanel.Children.Add(MakeHint(st.Running ? "正在等待第一轮 4 秒探测样本…" : "未开启加速，启动后自动每 4 秒探测链路健康。", topMargin: 0, bottomMargin: 0));
        }
    }

    private void AddCheckRow(string key, string val, bool ok)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, 5) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(145) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var k = new TextBlock { Text = key, FontSize = 12.5 };
        k.SetResourceReference(TextBlock.ForegroundProperty, "DimBrush");
        g.Children.Add(k);

        var v = new TextBlock { Text = (ok ? "✓ " : "! ") + val, FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
        v.SetResourceReference(TextBlock.ForegroundProperty, ok ? "OkBrush" : "WarnBrush");
        Grid.SetColumn(v, 1);
        g.Children.Add(v);
        _checksPanel.Children.Add(g);
    }

    private static void AddKv(StackPanel host, string key, string val)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(145) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var k = new TextBlock { Text = key, FontSize = 12.5 };
        k.SetResourceReference(TextBlock.ForegroundProperty, "DimBrush");
        g.Children.Add(k);

        var v = new TextBlock { Text = val, FontSize = 12.5, FontWeight = FontWeights.SemiBold };
        v.SetResourceReference(TextBlock.ForegroundProperty, "InkBrush");
        Grid.SetColumn(v, 1);
        g.Children.Add(v);
        host.Children.Add(g);
    }

    private async Task RunDiagAsync(bool repair)
    {
        var ct = _cts.Token;
        _checkBtn.IsEnabled = false;
        _repairBtn.IsEnabled = false;
        _diagResultPanel.Children.Clear();
        _diagResultPanel.Children.Add(MakeHint(repair ? "正在补充专用网络防火墙规则…" : "正在检查 DNS 与防火墙规则…", topMargin: 0));
        try
        {
            var res = await _vm.Controller.DiagnoseAsync(repair, isLocal: true, ct);
            if (_closed) return;
            _diagResultPanel.Children.Clear();
            AddDiagLine("DNS 检查", res.Dns);
            AddDiagLine("防火墙规则", res.Firewall);
            _repairBtn.Visibility = res.CanRepair ? Visibility.Visible : Visibility.Collapsed;
            if (repair) _vm.ShowToast("防火墙规则核对完成");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (_closed) return;
            _diagResultPanel.Children.Clear();
            _diagResultPanel.Children.Add(MakeHint(ex.Message, topMargin: 0));
        }
        finally
        {
            if (!_closed)
            {
                _checkBtn.IsEnabled = true;
                _repairBtn.IsEnabled = true;
            }
        }
    }

    private void AddDiagLine(string label, CheckResult r)
    {
        var tb = new TextBlock
        {
            Text = $"{label}：{r.Text}",
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 4),
        };
        var brushKey = r.Level switch
        {
            "ok" => "OkBrush",
            "block" or "error" => "DangerBrush",
            _ => "WarnBrush",
        };
        tb.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        _diagResultPanel.Children.Add(tb);
    }

    private async Task OnHttpProbeAsync()
    {
        _httpBtn.IsEnabled = false;
        _natBtn.IsEnabled = false;
        _httpResultText.Text = "HTTP 延迟：正在检测当前线路…";
        try
        {
            var (ok, summary) = await _vm.CheckCurrentRouteAsync();
            if (_closed) return;
            _httpResultText.Text = ok ? $"HTTP 检测完成：{summary}" : $"HTTP 检测失败：{summary}";
        }
        catch (Exception ex)
        {
            if (_closed) return;
            _httpResultText.Text = $"HTTP 检测失败：{ex.Message}";
        }
        finally
        {
            if (!_closed)
            {
                _httpBtn.IsEnabled = true;
                _natBtn.IsEnabled = true;
                RefreshSnapshot();
            }
        }
    }

    private async Task OnNatProbeAsync()
    {
        if (!_vm.IsBoosting)
        {
            _udpResultText.Text = "请先开启加速后再检测当前线路 UDP (STUN)。";
            return;
        }
        var ct = _cts.Token;
        _httpBtn.IsEnabled = false;
        _natBtn.IsEnabled = false;
        _udpResultText.Text = "正在通过当前节点向 STUN 服务器发送 UDP 探测…";
        try
        {
            var updated = await _vm.Controller.TestNatAsync(ct);
            if (_closed) return;
            _vm.ApplyStatus(updated);
            if (updated.Nat is { } nat)
                _udpResultText.Text = $"{nat.NatType} ({nat.Label}) · RTT {nat.RttMs} ms · {nat.Detail}";
            else
                _udpResultText.Text = "未返回 UDP 探测结果。";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (_closed) return;
            _udpResultText.Text = $"UDP 检测失败：{ex.Message}";
        }
        finally
        {
            if (!_closed)
            {
                _httpBtn.IsEnabled = true;
                _natBtn.IsEnabled = true;
                RefreshSnapshot();
            }
        }
    }
}
