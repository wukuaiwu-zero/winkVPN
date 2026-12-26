using System.Windows;
using System.Windows.Controls;
using WinkVPN.Core.Models;
using WinkVPN.Windows.ViewModels;
using Clipboard = System.Windows.Clipboard;

namespace WinkVPN.Windows.Views.Dialogs;

public sealed class GuideDialog : DialogWindow
{
    public GuideDialog(MainViewModel vm, Action openSettings)
        : base("Switch 配网教程", "3 步完成主机连接", width: 560, maxHeight: 700)
    {
        var st = vm.Status;
        var isDownload = st.Mode == WinkModes.DownloadProxy;

        BodyPanel.Children.Add(MakeSectionHeader("01  确认设备和 IP", topMargin: 0));
        BodyPanel.Children.Add(MakeHint("核对 Switch「互联网」中的 IP 与 MAC。点击首页「修改 IP → 查找局域网设备」选中主机并保存后，下次启动会自动跟随已绑定 MAC 的活跃地址。", topMargin: 0, bottomMargin: 6));
        BodyPanel.Children.Add(MakeHint("电脑建议接网线，Switch 连同一路由器下可互通的 Wi-Fi。强烈建议保留 2.4 GHz 日常自动联网，用 5 GHz 专门配置加速。", topMargin: 0, bottomMargin: 8));

        BodyPanel.Children.Add(MakeSectionHeader("02  选择模式并按表填写", topMargin: 4));
        BodyPanel.Children.Add(MakeHint(isDownload
            ? "当前为【轻量下载模式】：Switch 保持自动 IP、路由器网关与自动 DNS，仅需开启代理服务器并填写电脑 IP 与代理端口，无需认证。"
            : "当前为【主机网关模式】：在 Switch Wi-Fi「更改设置」中将 IP 地址与 DNS 设为手动，代理服务器设为关闭，按下方参数逐项填写。", topMargin: 0, bottomMargin: 8));

        // Copyable parameters table
        var rows = new StackPanel();
        if (isDownload)
        {
            AddParamRow(rows, "代理服务器", st.Net.PcIp, vm);
            AddParamRow(rows, "代理端口", st.ProxyPort.ToString(), vm);
            AddParamRow(rows, "Switch 实际 IP", st.Net.SuggestedNsIp, vm);
            AddParamRow(rows, "网关 / DNS", "自动获取", vm, copyable: false);
        }
        else
        {
            AddParamRow(rows, "IP 地址", st.Net.SuggestedNsIp, vm);
            AddParamRow(rows, "子网掩码", st.Net.SubnetMask, vm);
            AddParamRow(rows, "网关（电脑 IP）", st.Net.PcIp, vm);
            AddParamRow(rows, "首选 DNS", string.IsNullOrEmpty(st.SwitchDns) ? WinkModes.SwitchFallbackDns : st.SwitchDns, vm);
            AddParamRow(rows, "代理服务器", "关闭", vm, copyable: false);
        }
        BodyPanel.Children.Add(MakeCard(rows));

        if (!isDownload && st.DnsPortBusy && !string.IsNullOrEmpty(st.DnsNote))
            BodyPanel.Children.Add(MakeHint($"DNS 提醒：{st.DnsNote}", topMargin: 0, bottomMargin: 6));

        BodyPanel.Children.Add(MakeSectionHeader("03  测试连接与收尾", topMargin: 4));
        BodyPanel.Children.Add(MakeHint(isDownload
            ? "保存后打开 eShop 开始下载，看到首页出现主机速率即已生效。下载结束后请关闭 Switch 代理服务器。"
            : "保存后先在 Switch 执行「测试连接」，再进入 eShop 下载或测试联机进房。停止加速或关电脑前，请先将 Switch 切回日常自动 Wi-Fi。", topMargin: 0, bottomMargin: 0));

        var settingsBtn = MakeButton("打开设置", "PrimaryButton");
        settingsBtn.Click += (_, _) => { Close(); openSettings(); };
        FooterPanel.Children.Add(settingsBtn);
    }

    private static void AddParamRow(StackPanel host, string key, string value, MainViewModel vm, bool copyable = true)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var k = new TextBlock { Text = key, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        k.SetResourceReference(TextBlock.ForegroundProperty, "DimBrush");
        g.Children.Add(k);

        var val = string.IsNullOrEmpty(value) ? "—" : value;
        var v = new TextBlock { Text = val, FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        v.SetResourceReference(TextBlock.FontFamilyProperty, "MonoFont");
        v.SetResourceReference(TextBlock.ForegroundProperty, "InkBrush");
        Grid.SetColumn(v, 1);
        g.Children.Add(v);

        if (copyable && !string.IsNullOrEmpty(value))
        {
            var btn = MakeButton("复制", "PillButton", leftMargin: 8);
            btn.Click += (_, _) =>
            {
                Clipboard.SetText(value);
                vm.ShowToast($"已复制 {key}：{value}");
            };
            Grid.SetColumn(btn, 2);
            g.Children.Add(btn);
        }

        host.Children.Add(g);
    }
}
