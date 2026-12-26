using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using WinkVPN.Windows.Platform;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using Point = System.Windows.Point;

namespace WinkVPN.Windows.Themes;

public sealed record ThemeSpec(
    string Key,
    string Name,
    string Subtitle,
    bool IsDark,
    string Bg,
    string Panel,
    string PanelAlt,
    string Line,
    string Ink,
    string Dim,
    string Accent,
    string Ok,
    string Danger,
    string Warn,
    string JoyLeft,
    string JoyRight,
    string HeroStart,
    string HeroMid,
    string HeroEnd,
    string HeroInk,
    string CtaBg,
    string CtaFg);

public static class ThemeManager
{
    public static readonly IReadOnlyList<ThemeSpec> AllThemes =
    [
        new("tide", "深海薄荷", "默认深色 · 清爽低眩光", true,
            "#0A101C", "#121D2C", "#172538", "#243344", "#F0F6FF", "#9DACC1",
            "#5BE6C8", "#66EAC0", "#FF8F86", "#F7C86B", "#44DDF4", "#FF7964",
            "#102339", "#114957", "#16666A", "#FFFFFF", "#67F0CD", "#052F31"),

        new("light", "晨雾白", "日间浅色 · 高对比清晰", false,
            "#F5F6FB", "#FFFFFF", "#EEF0F8", "#E3E6F2", "#191D32", "#646B81",
            "#484AD1", "#007B60", "#B93250", "#C07A00", "#60CEFF", "#FF8066",
            "#242361", "#4349BD", "#898AFB", "#FFFFFF", "#FFFFFF", "#303687"),

        new("quantum", "午夜黑", "星轨深蓝 · 沉浸暗夜", true,
            "#10111A", "#1B1D2D", "#23263B", "#30334A", "#F4F5FF", "#B0B4CF",
            "#AEACFF", "#71E4C2", "#FF8EAA", "#F7C86B", "#60CEFF", "#FF8066",
            "#272857", "#373B91", "#7361D7", "#FFFFFF", "#FFFFFF", "#2B2F7D"),

        new("sea", "海盐青", "浅青薄荷 · 通透自然", false,
            "#EFF8F7", "#FFFFFF", "#E4F3F1", "#D8E8E7", "#123638", "#506E72",
            "#06726E", "#007B60", "#C43B52", "#B87800", "#30DDBA", "#FF9860",
            "#053441", "#0C757B", "#60D6C2", "#FFFFFF", "#FFFFFF", "#006C69"),

        new("switch", "经典红蓝", "Switch OLED 红蓝配色", false,
            "#F4F6FA", "#FFFFFF", "#EDF1F8", "#DFE5F0", "#162030", "#5C687C",
            "#006AAE", "#008265", "#CC2A41", "#C47D00", "#00CAFA", "#FF4A40",
            "#10334E", "#136998", "#2B93C8", "#FFFFFF", "#FFFFFF", "#C21E30"),

        new("zelda", "塞尔达", "海拉鲁深林与圣三角金", true,
            "#0C211F", "#142F2B", "#1B3D37", "#304943", "#FAF5DE", "#AAC4B7",
            "#F2D38B", "#6AE8BF", "#FF9B87", "#F5CF67", "#71ECC1", "#F5CF67",
            "#103632", "#10665B", "#49B18A", "#FFF6D5", "#FFE9AD", "#183C34"),

        new("pika", "皮卡丘", "明快电光黄与暖棕字色", false,
            "#FFFAE9", "#FFFEF7", "#FDF4D7", "#EFE3C0", "#35261F", "#746150",
            "#A84014", "#177E5C", "#C53030", "#B06A00", "#FFE343", "#FF422A",
            "#FFDA49", "#FFBE16", "#FFA52C", "#382519", "#39271D", "#FFF4B6"),

        new("kirby", "星之卡比", "粉紫梦幻柔和色调", false,
            "#FFF3F8", "#FFFCFF", "#FBE8F3", "#F1D9E9", "#442140", "#83617D",
            "#AF2867", "#1B8366", "#C82D5F", "#B87800", "#FF87BD", "#FFE15C",
            "#FFB5D2", "#F598C8", "#B39AFF", "#541640", "#8D225E", "#FFFFFF"),
    ];

    public static string CurrentThemeKey { get; private set; } = "tide";
    public static ThemeSpec ActiveSpec { get; private set; } = AllThemes[0];

    public static event Action<ThemeSpec>? ThemeChanged;
    private static bool _systemHooked;

    public static void EnsureSystemThemeListener()
    {
        if (_systemHooked || !RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;
        _systemHooked = true;
        try { SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged; } catch { }
    }

    public static void Shutdown()
    {
        if (!_systemHooked) return;
        _systemHooked = false;
        try { SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged; } catch { }
    }

    private static void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General || CurrentThemeKey != "system") return;
        System.Windows.Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            if (CurrentThemeKey == "system") Apply("system");
        });
    }

    public static ThemeSpec Resolve(string? key)
    {
        if (string.IsNullOrWhiteSpace(key) || key == "system")
        {
            return IsWindowsLightTheme() ? AllThemes.First(t => t.Key == "light") : AllThemes[0];
        }
        return AllThemes.FirstOrDefault(t => t.Key == key) ?? AllThemes[0];
    }

    public static void Apply(string? key)
    {
        CurrentThemeKey = string.IsNullOrWhiteSpace(key) ? "tide" : key;
        var spec = Resolve(CurrentThemeKey);
        ActiveSpec = spec;

        var res = System.Windows.Application.Current?.Resources;
        if (res is null) return;

        SetBrush(res, "BgBrush", spec.Bg);
        SetBrush(res, "PanelBrush", spec.Panel);
        SetBrush(res, "PanelAltBrush", spec.PanelAlt);
        SetBrush(res, "LineBrush", spec.Line);
        SetBrush(res, "InkBrush", spec.Ink);
        SetBrush(res, "DimBrush", spec.Dim);
        SetBrush(res, "AccentBrush", spec.Accent);
        SetBrush(res, "OkBrush", spec.Ok);
        SetBrush(res, "DangerBrush", spec.Danger);
        SetBrush(res, "WarnBrush", spec.Warn);
        SetBrush(res, "JoyLeftBrush", spec.JoyLeft);
        SetBrush(res, "JoyRightBrush", spec.JoyRight);
        SetBrush(res, "HeroInkBrush", spec.HeroInk);
        SetBrush(res, "CtaBgBrush", spec.CtaBg);
        SetBrush(res, "CtaFgBrush", spec.CtaFg);

        var accentColor = ParseColor(spec.Accent);
        var tintColor = Color.FromArgb(spec.IsDark ? (byte)36 : (byte)24, accentColor.R, accentColor.G, accentColor.B);
        res["AccentTintBrush"] = Freeze(new SolidColorBrush(tintColor));

        var dangerColor = ParseColor(spec.Danger);
        res["DangerTintBrush"] = Freeze(new SolidColorBrush(Color.FromArgb(spec.IsDark ? (byte)42 : (byte)24, dangerColor.R, dangerColor.G, dangerColor.B)));

        var okColor = ParseColor(spec.Ok);
        res["OkTintBrush"] = Freeze(new SolidColorBrush(Color.FromArgb(spec.IsDark ? (byte)36 : (byte)22, okColor.R, okColor.G, okColor.B)));

        var heroBrush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 0.85),
            GradientStops =
            [
                new GradientStop(ParseColor(spec.HeroStart), 0.0),
                new GradientStop(ParseColor(spec.HeroMid), 0.56),
                new GradientStop(ParseColor(spec.HeroEnd), 1.0),
            ],
        };
        res["HeroBrush"] = Freeze(heroBrush);

        foreach (Window win in System.Windows.Application.Current!.Windows)
            ApplyWindowDwm(win, spec.IsDark);

        ThemeChanged?.Invoke(spec);
    }

    public static void ApplyWindowDwm(Window window, bool? darkOverride = null)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        var dark = (darkOverride ?? ActiveSpec.IsDark) ? 1 : 0;
        _ = NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

        var round = NativeMethods.DWMWCP_ROUND;
        _ = NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
    }

    private static bool IsWindowsLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var val = key?.GetValue("AppsUseLightTheme");
            return val is int i && i != 0;
        }
        catch { return false; }
    }

    private static readonly ConcurrentDictionary<string, Color> ColorCache = new(StringComparer.OrdinalIgnoreCase);

    private static void SetBrush(ResourceDictionary res, string name, string hex) =>
        res[name] = Freeze(new SolidColorBrush(ParseColor(hex)));

    public static Color ParseColor(string hex) =>
        ColorCache.GetOrAdd(hex, static h => (Color)ColorConverter.ConvertFromString(h));

    private static T Freeze<T>(T freezable) where T : Freezable
    {
        if (freezable.CanFreeze) freezable.Freeze();
        return freezable;
    }
}
