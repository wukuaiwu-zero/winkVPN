using System.Windows;
using System.Windows.Controls;
using WinkVPN.Core.Models;
using WinkVPN.Windows.ViewModels;

namespace WinkVPN.Windows.Views.Dialogs;

public sealed class ReportsDialog : DialogWindow
{
    public ReportsDialog(MainViewModel vm)
        : base("加速记录", "最近 20 次本机运行统计", width: 580, maxHeight: 700, toastSource: vm)
    {
        BodyPanel.Children.Add(MakeHint("下载均速按有持续增量的采样时段计算，探测指标取该线路最后 10 个样本。实际游戏体验请在主机确认。", topMargin: 0, bottomMargin: 10));

        var sessions = vm.Status.Sessions;
        if (sessions is null || sessions.Count == 0)
        {
            BodyPanel.Children.Add(MakeCard(MakeHint("暂无加速记录，完成一次加速后会自动保存。", topMargin: 4, bottomMargin: 4), bottomMargin: 0));
            return;
        }

        // Order explicitly newest-first (WinkController prepends index 0, but ordering by timestamp guarantees it).
        foreach (var s in sessions.OrderByDescending(x => x.At))
        {
            var cardStack = new StackPanel();
            var dt = s.At > 0
                ? DateTimeOffset.FromUnixTimeMilliseconds(s.At).ToLocalTime().ToString("MM-dd HH:mm")
                : "—";
            var modeName = s.Mode switch
            {
                WinkModes.DownloadProxy => "轻量下载",
                WinkModes.GlobalRule => "全局分流",
                _ => "主机网关",
            };
            var gameName = MainViewModel.GamePresets.TryGetValue(s.Game ?? "", out var g) ? g.Label : "通用";

            var header = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var title = new TextBlock
            {
                Text = $"{dt}  ·  {modeName} / {gameName}{(s.Failed ? "  [异常退出]" : "")}",
                FontSize = 13,
                FontWeight = FontWeights.Bold,
            };
            title.SetResourceReference(TextBlock.ForegroundProperty, s.Failed ? "DangerBrush" : "InkBrush");
            header.Children.Add(title);

            var total = new TextBlock
            {
                Text = $"{s.Bytes / 1_000_000.0:0.1} MB · 均速 {MainViewModel.FormatRate(s.AverageBps)}",
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
            };
            total.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
            Grid.SetColumn(total, 1);
            header.Children.Add(total);
            cardStack.Children.Add(header);

            if (!string.IsNullOrEmpty(s.Main))
                cardStack.Children.Add(MakeHint($"主线路：{s.Main}", topMargin: 0, bottomMargin: 4));

            foreach (var line in s.Lines)
            {
                var parts = new List<string> { line.Tag };
                if (line.PeakBps > 0) parts.Add($"峰值 {MainViewModel.FormatRate(line.PeakBps)}");
                if (line.Bytes > 0) parts.Add($"{line.Bytes / 1_000_000.0:0.1} MB");
                if (line.Samples > 0) parts.Add($"{(line.Source ?? "probe").ToUpperInvariant()} {line.AvgMs}ms / 抖动 {line.JitterMs}ms / 丢失 {line.LossRate:0.#}%");

                var tb = new TextBlock
                {
                    Text = "  • " + string.Join(" · ", parts),
                    FontSize = 11.5,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 1, 0, 1),
                };
                tb.SetResourceReference(TextBlock.ForegroundProperty, "DimBrush");
                cardStack.Children.Add(tb);
            }

            BodyPanel.Children.Add(MakeCard(cardStack));
        }
    }
}
