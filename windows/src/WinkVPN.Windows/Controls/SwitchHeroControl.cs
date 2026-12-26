using System.Windows;
using System.Windows.Media;
using WinkVPN.Windows.Themes;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using Rect = System.Windows.Rect;

namespace WinkVPN.Windows.Controls;

/// <summary>
/// Pure native WPF DirectX-accelerated vector Switch OLED console illustration.
/// Reacts live to active theme Joy-Con colors and boost state — zero WebView, zero per-frame brush allocation.
/// </summary>
public sealed class SwitchHeroControl : FrameworkElement
{
    public static readonly DependencyProperty IsBoostingProperty =
        DependencyProperty.Register(nameof(IsBoosting), typeof(bool), typeof(SwitchHeroControl),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public bool IsBoosting
    {
        get => (bool)GetValue(IsBoostingProperty);
        set => SetValue(IsBoostingProperty, value);
    }

    // Static frozen theme-invariant brushes & pens (zero allocations on render)
    private static readonly SolidColorBrush ShellBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x16, 0x1A, 0x29)));
    private static readonly SolidColorBrush BezelBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x0D, 0x10, 0x1B)));
    private static readonly SolidColorBrush StickOuterBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x28, 0x2C, 0x40)));
    private static readonly SolidColorBrush StickInnerBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x13, 0x16, 0x24)));
    private static readonly SolidColorBrush ShadowBrush = Freeze(new SolidColorBrush(Color.FromArgb(80, 0, 0, 0)));
    private static readonly Pen RimPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(120, 255, 255, 255))), 1.2));
    private static readonly Pen StickRimPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(90, 255, 255, 255))), 0.8));
    private static readonly Pen OuterRingPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(65, 255, 255, 255))), 1.0));
    private static readonly Pen InnerRingIdlePen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(75, 255, 255, 255))), 1.2));
    private static readonly Pen InnerRingBoostPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(160, 255, 255, 255))), 1.2));
    private static readonly Pen EmblemIdlePen = Freeze(new Pen(Brushes.White, 3.0) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round });

    private ThemeSpec? _cachedSpec;
    private SolidColorBrush? _joyL;
    private SolidColorBrush? _joyR;
    private Pen? _emblemBoostPen;
    private LinearGradientBrush? _screenGrad;
    private RadialGradientBrush? _glowBrush;

    public SwitchHeroControl()
    {
        ClipToBounds = true;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ThemeManager.ThemeChanged -= OnThemeChanged;
        ThemeManager.ThemeChanged += OnThemeChanged;
        _cachedSpec = null;
        InvalidateVisual();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => ThemeManager.ThemeChanged -= OnThemeChanged;

    private void OnThemeChanged(ThemeSpec _)
    {
        _cachedSpec = null;
        Dispatcher.InvokeAsync(InvalidateVisual);
    }

    private void EnsureThemeCache(ThemeSpec spec)
    {
        if (ReferenceEquals(_cachedSpec, spec)) return;
        _cachedSpec = spec;

        var accentColor = ThemeManager.ParseColor(spec.Accent);
        _joyL = Freeze(new SolidColorBrush(ThemeManager.ParseColor(spec.JoyLeft)));
        _joyR = Freeze(new SolidColorBrush(ThemeManager.ParseColor(spec.JoyRight)));
        _emblemBoostPen = Freeze(new Pen(Freeze(new SolidColorBrush(accentColor)), 3.0)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
        });
        _screenGrad = Freeze(new LinearGradientBrush(
            ThemeManager.ParseColor(spec.HeroStart),
            ThemeManager.ParseColor(spec.HeroEnd),
            new Point(0, 0), new Point(1, 1)));
        _glowBrush = Freeze(new RadialGradientBrush(
            Color.FromArgb(95, accentColor.R, accentColor.G, accentColor.B),
            Color.FromArgb(0, accentColor.R, accentColor.G, accentColor.B)));
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w < 40 || h < 40) return;

        var spec = ThemeManager.ActiveSpec;
        EnsureThemeCache(spec);

        var boosting = IsBoosting;
        dc.PushTransform(new RotateTransform(-6.5, w * 0.52, h * 0.54));

        var cw = Math.Min(w * 0.86, 260);
        var ch = cw * 0.43;
        var x = (w - cw) * 0.5;
        var y = (h - ch) * 0.52;
        var joyW = cw * 0.145;
        var radius = ch * 0.25;

        if (boosting)
        {
            dc.DrawEllipse(_glowBrush, null, new Point(x + cw * 0.5, y + ch * 0.5), cw * 0.62, ch * 0.72);
        }

        // Drop shadow body
        dc.DrawRoundedRectangle(ShadowBrush, null, new Rect(x + 3, y + 10, cw, ch), radius, radius);

        // Left & Right Joy-Cons clipped by outer rounded console silhouette
        var bodyClip = new RectangleGeometry(new Rect(x, y, cw, ch), radius, radius);
        bodyClip.Freeze();
        dc.PushClip(bodyClip);

        dc.DrawRectangle(_joyL, null, new Rect(x, y, joyW, ch));
        dc.DrawRectangle(_joyR, null, new Rect(x + cw - joyW, y, joyW, ch));
        dc.DrawRectangle(ShellBrush, null, new Rect(x + joyW, y, cw - joyW * 2, ch));

        // Inner OLED glass screen
        var screenRect = new Rect(x + joyW + 7, y + 7, cw - joyW * 2 - 14, ch - 14);
        dc.DrawRoundedRectangle(BezelBrush, null, new Rect(screenRect.X - 2, screenRect.Y - 2, screenRect.Width + 4, screenRect.Height + 4), 5, 5);
        dc.DrawRoundedRectangle(_screenGrad, null, screenRect, 4, 4);

        // Screen thematic vector art (signal rings & horizon)
        var screenClip = new RectangleGeometry(screenRect, 4, 4);
        screenClip.Freeze();
        dc.PushClip(screenClip);

        var cx = screenRect.X + screenRect.Width * 0.5;
        var cy = screenRect.Y + screenRect.Height * 0.5;
        dc.DrawEllipse(null, boosting ? InnerRingBoostPen : InnerRingIdlePen, new Point(cx, cy), screenRect.Height * 0.28, screenRect.Height * 0.28);
        dc.DrawEllipse(null, OuterRingPen, new Point(cx, cy), screenRect.Height * 0.44, screenRect.Height * 0.44);

        // Wink "W" emblem in center of screen
        var wGeo = new StreamGeometry();
        using (var g = wGeo.Open())
        {
            g.BeginFigure(new Point(cx - 17, cy - 8), false, false);
            g.PolyLineTo([
                new Point(cx - 10, cy + 9),
                new Point(cx, cy - 4),
                new Point(cx + 10, cy + 9),
                new Point(cx + 17, cy - 8),
            ], true, true);
        }
        wGeo.Freeze();
        dc.DrawGeometry(null, boosting ? _emblemBoostPen : EmblemIdlePen, wGeo);
        dc.DrawEllipse(_joyR, null, new Point(cx + 9, cy - 11), 2.8, 2.8);
        dc.Pop();

        dc.Pop(); // end bodyClip

        // Outer metallic highlight rim
        dc.DrawRoundedRectangle(null, RimPen, new Rect(x, y, cw, ch), radius, radius);

        // Left & Right Analog Sticks + D-Pad buttons
        var lx = x + joyW * 0.5;
        var rx = x + cw - joyW * 0.5;
        DrawStick(dc, new Point(lx, y + ch * 0.32), ch * 0.095);
        DrawButtons(dc, new Point(lx, y + ch * 0.66), ch * 0.085);
        DrawButtons(dc, new Point(rx, y + ch * 0.34), ch * 0.085);
        DrawStick(dc, new Point(rx, y + ch * 0.66), ch * 0.095);

        dc.Pop();
    }

    private static void DrawStick(DrawingContext dc, Point center, double r)
    {
        dc.DrawEllipse(StickOuterBrush, StickRimPen, center, r, r);
        dc.DrawEllipse(StickInnerBrush, null, center, r * 0.65, r * 0.65);
    }

    private static void DrawButtons(DrawingContext dc, Point center, double spread)
    {
        var r = Math.Max(2.2, spread * 0.32);
        dc.DrawEllipse(StickInnerBrush, null, new Point(center.X - spread, center.Y), r, r);
        dc.DrawEllipse(StickInnerBrush, null, new Point(center.X + spread, center.Y), r, r);
        dc.DrawEllipse(StickInnerBrush, null, new Point(center.X, center.Y - spread), r, r);
        dc.DrawEllipse(StickInnerBrush, null, new Point(center.X, center.Y + spread), r, r);
    }

    private static T Freeze<T>(T freezable) where T : Freezable
    {
        if (freezable.CanFreeze) freezable.Freeze();
        return freezable;
    }
}
