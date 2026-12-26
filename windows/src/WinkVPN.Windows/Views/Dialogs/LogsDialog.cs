using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using WinkVPN.Windows.Platform;
using WinkVPN.Windows.ViewModels;
using TextBox = System.Windows.Controls.TextBox;

namespace WinkVPN.Windows.Views.Dialogs;

public sealed class LogsDialog : DialogWindow
{
    private readonly MainViewModel _vm;
    private readonly TextBox _logBox;
    private bool _hasRealLogs;

    public LogsDialog(MainViewModel vm)
        : base("运行日志", "sing-box 内核与网关日志", width: 680, maxHeight: 680, toastSource: vm)
    {
        _vm = vm;

        _logBox = new TextBox
        {
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Height = Math.Min(460, Math.Max(220, MaxHeight - 160)),
            FontSize = 12,
            Padding = new Thickness(12),
            BorderThickness = new Thickness(1),
        };
        _logBox.SetResourceReference(TextBox.FontFamilyProperty, "MonoFont");
        _logBox.SetResourceReference(TextBox.BackgroundProperty, "PanelBrush");
        _logBox.SetResourceReference(TextBox.ForegroundProperty, "InkBrush");
        _logBox.SetResourceReference(TextBox.BorderBrushProperty, "LineBrush");
        BodyPanel.Children.Add(_logBox);

        var openDirBtn = MakeButton("打开数据目录", "GhostButton");
        openDirBtn.Click += (_, _) =>
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = _vm.Controller.Store.DataDir,
                    UseShellExecute = true,
                });
            }
            catch (Exception ex) { _vm.ShowToast(ex.Message); }
        };
        AddFooterButton(openDirBtn);

        var refreshBtn = MakeButton("刷新日志", "GhostButton", leftMargin: 8);
        refreshBtn.Click += (_, _) => LoadLogs();
        AddFooterButton(refreshBtn);

        var copyBtn = MakeButton("复制全部", "PrimaryButton", leftMargin: 8);
        copyBtn.Click += (_, _) =>
        {
            if (!_hasRealLogs)
            {
                _vm.ShowToast("当前没有可复制的运行日志");
                return;
            }
            _vm.ShowToast(UiClipboard.TryCopy(_logBox.Text) ? "已复制运行日志" : "剪贴板被占用，请重试");
        };
        AddFooterButton(copyBtn);

        LoadLogs();
    }

    private void LoadLogs()
    {
        var lines = _vm.Controller.Runner.Logs;
        _hasRealLogs = lines.Count > 0;
        _logBox.Text = _hasRealLogs ? string.Join(Environment.NewLine, lines) : "（暂无运行日志）";
        _logBox.ScrollToEnd();
    }
}
