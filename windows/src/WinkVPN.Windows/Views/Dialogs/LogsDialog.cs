using System.Windows;
using System.Windows.Controls;
using WinkVPN.Windows.ViewModels;
using Clipboard = System.Windows.Clipboard;
using TextBox = System.Windows.Controls.TextBox;

namespace WinkVPN.Windows.Views.Dialogs;

public sealed class LogsDialog : DialogWindow
{
    private readonly MainViewModel _vm;
    private readonly TextBox _logBox;

    public LogsDialog(MainViewModel vm)
        : base("运行日志", "sing-box 内核与网关日志", width: 680, maxHeight: 680)
    {
        _vm = vm;

        _logBox = new TextBox
        {
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Height = 460,
            FontSize = 12,
            Padding = new Thickness(12),
            BorderThickness = new Thickness(1),
        };
        _logBox.SetResourceReference(TextBox.FontFamilyProperty, "MonoFont");
        _logBox.SetResourceReference(TextBox.BackgroundProperty, "PanelBrush");
        _logBox.SetResourceReference(TextBox.ForegroundProperty, "InkBrush");
        _logBox.SetResourceReference(TextBox.BorderBrushProperty, "LineBrush");
        BodyPanel.Children.Add(_logBox);

        var refreshBtn = MakeButton("刷新日志", "GhostButton");
        refreshBtn.Click += (_, _) => LoadLogs();
        FooterPanel.Children.Add(refreshBtn);

        var copyBtn = MakeButton("复制全部", "PrimaryButton", leftMargin: 8);
        copyBtn.Click += (_, _) =>
        {
            Clipboard.SetText(_logBox.Text);
            _vm.ShowToast("已复制运行日志");
        };
        FooterPanel.Children.Add(copyBtn);

        LoadLogs();
    }

    private void LoadLogs()
    {
        var lines = _vm.Controller.Runner.Logs;
        _logBox.Text = lines.Count == 0 ? "（暂无运行日志）" : string.Join(Environment.NewLine, lines);
        _logBox.ScrollToEnd();
    }
}
