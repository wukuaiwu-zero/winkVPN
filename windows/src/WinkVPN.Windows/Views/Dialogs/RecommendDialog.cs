using System.Windows;
using System.Windows.Controls;
using WinkVPN.Core.Models;
using WinkVPN.Windows.ViewModels;
using Button = System.Windows.Controls.Button;

namespace WinkVPN.Windows.Views.Dialogs;

public sealed class RecommendDialog : DialogWindow
{
    private readonly MainViewModel _vm;
    private CancellationTokenSource? _cts;
    private readonly TextBlock _explainText;
    private readonly StackPanel _rankingPanel = new();
    private readonly Button _retryBtn;
    private readonly Button _applyBtn;
    private string _bestTag = "";
    private bool _closed;

    public RecommendDialog(MainViewModel vm)
        : base("智能推荐", vm.Scene == "game" ? "联机 STUN / 抖动综合评估" : "下载可达性与历史速率综合评估", width: 560, maxHeight: 680, toastSource: vm)
    {
        _vm = vm;
        var isGame = vm.Scene == "game";

        _explainText = MakeHint(isGame
            ? "正在对候选 UDP 线路进行 3 次 STUN 往返与抖动测评（临时内核仅本机监听）…"
            : "正在验证候选线路 HTTP 可达性并结合历史持续下载样本评分…", topMargin: 0, bottomMargin: 10);
        BodyPanel.Children.Add(_explainText);
        BodyPanel.Children.Add(MakeCard(_rankingPanel, bottomMargin: 0));

        _retryBtn = MakeButton("重新测评", "GhostButton");
        _retryBtn.Visibility = Visibility.Collapsed;
        _retryBtn.Click += async (_, _) => await RunSmartSelectAsync();
        AddFooterButton(_retryBtn);

        _applyBtn = MakeButton("使用推荐线路", "PrimaryButton", leftMargin: 8);
        _applyBtn.Visibility = Visibility.Collapsed;
        _applyBtn.Click += async (_, _) => await OnApplyTagAsync(_bestTag);
        AddFooterButton(_applyBtn);

        Loaded += async (_, _) => await RunSmartSelectAsync();
        Closed += (_, _) =>
        {
            _closed = true;
            try { _cts?.Cancel(); } catch { }
        };
    }

    private async Task RunSmartSelectAsync()
    {
        var candidates = _vm.PickSmartCandidates();
        if (candidates.Count == 0)
        {
            _explainText.Text = "当前场景没有可测评的候选线路，请先导入订阅。";
            return;
        }

        _retryBtn.Visibility = Visibility.Collapsed;
        _applyBtn.Visibility = Visibility.Collapsed;
        _bestTag = "";
        _rankingPanel.Children.Clear();
        _rankingPanel.Children.Add(MakeHint($"正在并发检测 {candidates.Count} 条候选线路，请稍候…", topMargin: 2, bottomMargin: 2));

        var cts = new CancellationTokenSource();
        _cts = cts;
        var ct = cts.Token;

        try
        {
            var res = await _vm.Controller.SmartSelectAsync(_vm.Scene, candidates, quick: false, ct);
            if (_closed || ct.IsCancellationRequested) return;

            _bestTag = res.Best;
            _rankingPanel.Children.Clear();

            if (res.Results.Count == 0)
            {
                _explainText.Text = "没有测出可用线路，请检查网络或尝试展开更多线路搜索。";
                _retryBtn.Visibility = Visibility.Visible;
                return;
            }

            var targetLabel = _vm.Scene == "download" && _vm.IsSplitActive ? "下载线路" : "主线路";
            _explainText.Text = string.IsNullOrEmpty(res.Best)
                ? "本次测评未发现达标线路，以下为明细："
                : $"推荐{targetLabel}：{res.Best}{(res.Rechecked ? "（复测确认）" : "")}（点击任意达标线路也可直接应用）";

            for (var i = 0; i < res.Results.Count; i++)
            {
                var r = res.Results[i];
                var isBest = r.Tag == res.Best;
                var row = new Border
                {
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(12, 9, 12, 9),
                    Margin = new Thickness(0, 0, 0, i == res.Results.Count - 1 ? 0 : 8),
                };
                row.SetResourceReference(Border.BackgroundProperty, isBest ? "AccentTintBrush" : "PanelAltBrush");
                row.SetResourceReference(Border.BorderBrushProperty, isBest ? "AccentBrush" : "LineBrush");

                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var left = new StackPanel();
                var title = new TextBlock
                {
                    Text = $"{i + 1}. {r.Tag}{(isBest ? "  ★ 推荐" : "")}",
                    FontSize = 13,
                    FontWeight = isBest ? FontWeights.Bold : FontWeights.SemiBold,
                };
                title.SetResourceReference(TextBlock.ForegroundProperty, isBest ? "AccentBrush" : "InkBrush");
                left.Children.Add(title);

                var sub = new TextBlock { Text = BuildMetricsText(r, _vm.Scene == "game"), FontSize = 11.5, Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap };
                sub.SetResourceReference(TextBlock.ForegroundProperty, "DimBrush");
                left.Children.Add(sub);
                g.Children.Add(left);

                var score = new TextBlock
                {
                    Text = $"{r.Score} 分",
                    FontSize = 14,
                    FontWeight = FontWeights.Bold,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(12, 0, 0, 0),
                };
                score.SetResourceReference(TextBlock.ForegroundProperty, r.Score > 0 ? "OkBrush" : "DangerBrush");
                Grid.SetColumn(score, 1);
                g.Children.Add(score);

                if (r.Score > 0)
                {
                    var useBtn = MakeButton("选用", isBest ? "PrimaryButton" : "PillButton", leftMargin: 10);
                    useBtn.Padding = new Thickness(10, 4, 10, 4);
                    useBtn.VerticalAlignment = VerticalAlignment.Center;
                    var tagCopy = r.Tag;
                    useBtn.Click += async (_, _) => await OnApplyTagAsync(tagCopy);
                    Grid.SetColumn(useBtn, 2);
                    g.Children.Add(useBtn);
                }

                row.Child = g;
                _rankingPanel.Children.Add(row);
            }

            _retryBtn.Visibility = Visibility.Visible;
            if (!string.IsNullOrEmpty(_bestTag))
            {
                _applyBtn.Content = $"应用推荐{targetLabel}：{_bestTag}";
                _applyBtn.Visibility = Visibility.Visible;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (_closed) return;
            _explainText.Text = $"智能推荐失败：{ex.Message}";
            _rankingPanel.Children.Clear();
            _retryBtn.Visibility = Visibility.Visible;
        }
        finally
        {
            if (ReferenceEquals(_cts, cts)) _cts = null;
            cts.Dispose();
        }
    }

    private static string BuildMetricsText(RouteRating r, bool game)
    {
        var parts = new List<string>();
        if (game)
        {
            if (r.Responses > 0) parts.Add($"STUN {r.Responses}/3 · {r.RttMs}ms · 抖动 {r.JitterMs}ms");
            else parts.Add("UDP 无响应");
        }
        if (r.HttpMs > 0) parts.Add($"HTTP {r.HttpMs}ms");
        if (r.SpeedBps > 0) parts.Add($"历史均速 {MainViewModel.FormatRate(r.SpeedBps)}");
        if (!string.IsNullOrEmpty(r.Hint)) parts.Add(r.Hint);
        return string.Join(" · ", parts);
    }

    private async Task OnApplyTagAsync(string tag)
    {
        if (string.IsNullOrEmpty(tag) || _vm.Busy) return;
        _applyBtn.IsEnabled = false;
        _retryBtn.IsEnabled = false;
        var forDownload = _vm.Scene == "download" && _vm.IsSplitActive;
        var ok = await _vm.SelectNodeAsync(tag, download: forDownload);
        if (ok && !_closed)
        {
            Close();
        }
        else if (!_closed)
        {
            _applyBtn.IsEnabled = true;
            _retryBtn.IsEnabled = true;
        }
    }
}
