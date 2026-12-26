using System.Drawing;
using System.Reflection;
using System.Windows.Forms;

namespace WinkVPN.Windows.Platform;

public sealed class TrayController : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ToolStripMenuItem _toggleBoostItem;
    private readonly ToolStripMenuItem _autoStartItem;
    private readonly Func<bool> _isBoosting;
    private readonly Func<bool> _isAutoStart;

    public TrayController(
        Action onOpenWindow,
        Action onToggleBoost,
        Func<bool> isBoosting,
        Func<bool> isAutoStart,
        Action onToggleAutoStart,
        Action onExit)
    {
        _isBoosting = isBoosting;
        _isAutoStart = isAutoStart;

        var menu = new ContextMenuStrip();
        var openItem = new ToolStripMenuItem("打开 WinkVPN 控制台", null, (_, _) => onOpenWindow())
        {
            Font = new Font(menu.Font, FontStyle.Bold),
        };
        _toggleBoostItem = new ToolStripMenuItem("开启 Switch 加速", null, (_, _) => onToggleBoost());
        _autoStartItem = new ToolStripMenuItem("开机静默自启", null, (_, _) => onToggleAutoStart());
        var exitItem = new ToolStripMenuItem("退出 WinkVPN", null, (_, _) => onExit());

        menu.Items.Add(openItem);
        menu.Items.Add(_toggleBoostItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_autoStartItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(exitItem);

        menu.Opening += (_, _) =>
        {
            _toggleBoostItem.Text = _isBoosting() ? "停止 Switch 加速" : "开启 Switch 加速";
            _autoStartItem.Checked = _isAutoStart();
        };

        _notifyIcon = new NotifyIcon
        {
            Icon = LoadAppIcon(),
            Text = "WinkVPN - 未加速",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) onOpenWindow();
        };
        _notifyIcon.DoubleClick += (_, _) => onOpenWindow();
    }

    public void UpdateTooltip(string text)
    {
        // NotifyIcon.Text limit is 63 chars on older shell APIs, 127 on modern; keep <= 63 safely.
        var trimmed = text.Length > 63 ? text[..62] + "…" : text;
        _notifyIcon.Text = trimmed;
    }

    private static Icon LoadAppIcon()
    {
        try
        {
            using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("WinkVPN.Assets.winkvpn.ico");
            if (s is not null) return new Icon(s);
        }
        catch { }
        return SystemIcons.Application;
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.ContextMenuStrip?.Dispose();
        _notifyIcon.Icon?.Dispose();
        _notifyIcon.Dispose();
    }
}
