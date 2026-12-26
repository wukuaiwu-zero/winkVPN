using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using WinkVPN.Windows.Themes;

namespace WinkVPN.Windows.Platform;

public sealed class TrayController : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _toggleBoostItem;
    private readonly ToolStripMenuItem _autoStartItem;
    private readonly Font _boldFont;
    private readonly bool _ownsIcon;
    private readonly Func<bool> _isBoosting;
    private readonly Func<bool> _isAutoStart;
    private bool _disposed;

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

        _menu = new ContextMenuStrip { ShowImageMargin = true };
        _boldFont = new Font(_menu.Font, FontStyle.Bold);

        var openItem = new ToolStripMenuItem("打开 WinkVPN 控制台", null, (_, _) => onOpenWindow())
        {
            Font = _boldFont,
        };
        _toggleBoostItem = new ToolStripMenuItem("开启 Switch 加速", null, (_, _) => onToggleBoost());
        _autoStartItem = new ToolStripMenuItem("开机静默自启", null, (_, _) => onToggleAutoStart());
        var exitItem = new ToolStripMenuItem("退出 WinkVPN", null, (_, _) => onExit());

        _menu.Items.Add(openItem);
        _menu.Items.Add(_toggleBoostItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(_autoStartItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(exitItem);

        _menu.Opening += (_, _) =>
        {
            _toggleBoostItem.Text = _isBoosting() ? "停止 Switch 加速" : "开启 Switch 加速";
            _autoStartItem.Checked = _isAutoStart();
        };

        ApplyMenuTheme(ThemeManager.ActiveSpec);
        ThemeManager.ThemeChanged += OnThemeChanged;

        var (icon, owns) = LoadAppIcon();
        _ownsIcon = owns;

        _notifyIcon = new NotifyIcon
        {
            Icon = icon,
            Text = "WinkVPN - 未加速",
            ContextMenuStrip = _menu,
            Visible = true,
        };
        // Handle single left-click only (avoid double-click firing Show/Restore 3x).
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) onOpenWindow();
        };
    }

    private void OnThemeChanged(ThemeSpec spec)
    {
        if (_disposed) return;
        System.Windows.Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            if (!_disposed) ApplyMenuTheme(spec);
        });
    }

    private void ApplyMenuTheme(ThemeSpec spec)
    {
        var bg = ToGdi(spec.Panel);
        var fg = ToGdi(spec.Ink);
        _menu.BackColor = bg;
        _menu.ForeColor = fg;
        _menu.Renderer = new ToolStripProfessionalRenderer(new ThemedMenuColorTable(spec));
        foreach (ToolStripItem item in _menu.Items)
            item.ForeColor = fg;
    }

    public void UpdateTooltip(string text)
    {
        if (_disposed) return;
        _notifyIcon.Text = TruncateSafe(text, 63);
    }

    public void ShowBalloon(string title, string text, ToolTipIcon icon = ToolTipIcon.Warning)
    {
        if (_disposed || string.IsNullOrWhiteSpace(text)) return;
        try
        {
            _notifyIcon.ShowBalloonTip(3500, title, text, icon);
        }
        catch { }
    }

    private static string TruncateSafe(string text, int maxChars)
    {
        if (text.Length <= maxChars) return text;
        var cut = maxChars - 1;
        // Avoid splitting a UTF-16 surrogate pair (e.g., flag emojis in node tags).
        if (cut > 0 && char.IsHighSurrogate(text[cut - 1]))
            cut--;
        return text[..cut] + "…";
    }

    private static (Icon Icon, bool Owns) LoadAppIcon()
    {
        try
        {
            using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("WinkVPN.Assets.winkvpn.ico");
            if (s is not null)
                return (new Icon(s, SystemInformation.SmallIconSize), true);
        }
        catch { }
        return (SystemIcons.Application, false);
    }

    private static Color ToGdi(string hex)
    {
        var c = ThemeManager.ParseColor(hex);
        return Color.FromArgb(c.A, c.R, c.G, c.B);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ThemeManager.ThemeChanged -= OnThemeChanged;
        _notifyIcon.Visible = false;
        var icon = _notifyIcon.Icon;
        _notifyIcon.Icon = null;
        _notifyIcon.ContextMenuStrip = null;
        _notifyIcon.Dispose();
        if (_ownsIcon) icon?.Dispose();
        _menu.Dispose();
        _boldFont.Dispose();
    }

    private sealed class ThemedMenuColorTable(ThemeSpec spec) : ProfessionalColorTable
    {
        private readonly Color _bg = ToGdi(spec.Panel);
        private readonly Color _hover = ToGdi(spec.PanelAlt);
        private readonly Color _border = ToGdi(spec.Line);
        private readonly Color _accent = ToGdi(spec.Accent);

        public override Color ToolStripDropDownBackground => _bg;
        public override Color ImageMarginGradientBegin => _bg;
        public override Color ImageMarginGradientMiddle => _bg;
        public override Color ImageMarginGradientEnd => _bg;
        public override Color MenuBorder => _border;
        public override Color MenuItemBorder => _accent;
        public override Color MenuItemSelected => _hover;
        public override Color MenuItemSelectedGradientBegin => _hover;
        public override Color MenuItemSelectedGradientEnd => _hover;
        public override Color SeparatorDark => _border;
        public override Color SeparatorLight => _border;
        public override Color CheckBackground => _hover;
        public override Color CheckSelectedBackground => _hover;
    }
}
