using System.Windows;
using System.Windows.Media;
using WinkVPN.Windows.Themes;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using Rect = System.Windows.Rect;

namespace WinkVPN.Windows.Controls;

/// <summary>
/// Pure native WPF DirectX-accelerated vector Switch OLED console illustration.
/// Reacts live to active theme Joy-Con colors and boost state — zero WebView, zero SVG DOM!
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

    public SwitchHeroControl()
    {
        ThemeManager.ThemeChanged += _ => Dispatcher.InvokeAsync(InvalidateVisual);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w < 40 || h < 40) return;

        var spec = ThemeManager.ActiveSpec;
        var joyL = new SolidColorBrush(ThemeManager.ParseColor(spec.JoyLeft));
        var joyR = new SolidColorBrush(ThemeManager.ParseColor(spec.JoyRight));
        var accent = new SolidColorBrush(ThemeManager.ParseColor(spec.Accent));
        var shell = new SolidColorBrush(Color.FromRgb(0x16, 0x1A, 0x29));
        var bezel = new SolidColorBrush(Color.FromRgb(0x0D, 0x10, 0x1B));
        var stickOuter = new SolidColorBrush(Color.FromRgb(0x28, 0x2C, 0x40));
        var stickInner = new SolidColorBrush(Color.FromRgb(0x13, 0x16, 0x24));
        var rimPen = new Pen(new SolidColorBrush(Color.FromArgb(120, 255, 255, 255)), 1.2);

        dc.PushTransform(new RotateTransform(-6.5, w * 0.52, h * 0.54));

        var cw = Math.Min(w * 0.86, 260);
        var ch = cw * 0.43;
        var x = (w - cw) * 0.5;
        var y = (h - ch) * 0.52;
        var joyW = cw * 0.145;
        var radius = ch * 0.25;

        // Ambient glow when boosting
        if (IsBoosting)
        {
            var glowColor = ThemeManager.ParseColor(spec.Accent);
            var glowBrush = new RadialGradientBrush(
                Color.FromArgb(95, glowColor.R, glowColor.G, glowColor.B),
                Color.FromArgb(0, glowColor.R, glowColor.G, glowColor.B));
            dc.DrawEllipse(glowBrush, null, new Point(x + cw * 0.5, y + ch * 0.5), cw * 0.62, ch * 0.72);
        }

        // Drop shadow body
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(80, 0, 0, 0)), null,
            new Rect(x + 3, y + 10, cw, ch), radius, radius);

        // Left & Right Joy-Cons clipped by outer rounded console silhouette
        var bodyClip = new RectangleGeometry(new Rect(x, y, cw, ch), radius, radius);
        dc.PushClip(bodyClip);

        dc.DrawRectangle(joyL, null, new Rect(x, y, joyW, ch));
        dc.DrawRectangle(joyR, null, new Rect(x + cw - joyW, y, joyW, ch));
        dc.DrawRectangle(shell, null, new Rect(x + joyW, y, cw - joyW * 2, ch));

        // Inner OLED glass screen
        var screenRect = new Rect(x + joyW + 7, y + 7, cw - joyW * 2 - 14, ch - 14);
        var screenGrad = new LinearGradientBrush(
            ThemeManager.ParseColor(spec.HeroStart),
            ThemeManager.ParseColor(spec.HeroEnd),
            new Point(0, 0), new Point(1, 1));
        dc.DrawRoundedRectangle(bezel, null, new Rect(screenRect.X - 2, screenRect.Y - 2, screenRect.Width + 4, screenRect.Height + 4), 5, 5);
        dc.DrawRoundedRectangle(screenGrad, null, screenRect, 4, 4);

        // Screen thematic vector art (signal rings & horizon)
        dc.PushClip(new RectangleGeometry(screenRect, 4, 4));
        var waveBrush = new SolidColorBrush(Color.FromArgb(65, 255, 255, 255));
        var ringPen = new Pen(new SolidColorBrush(Color.FromArgb(IsBoosting ? (byte)160 : (byte)75, 255, 255, 255)), 1.2);
        var cx = screenRect.X + screenRect.Width * 0.5;
        var cy = screenRect.Y + screenRect.Height * 0.5;
        dc.DrawEllipse(null, ringPen, new Point(cx, cy), screenRect.Height * 0.28, screenRect.Height * 0.28);
        dc.DrawEllipse(null, new Pen(waveBrush, 1.0), new Point(cx, cy), screenRect.Height * 0.44, screenRect.Height * 0.44);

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
        dc.DrawGeometry(null, new Pen(IsBoosting ? accent : System.Windows.Media.Brushes.White, 3.0) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }, wGeo);
        dc.DrawEllipse(joyR, null, new Point(cx + 9, cy - 11), 2.8, 2.8);
        dc.Pop();

        dc.Pop(); // end bodyClip

        // Outer metallic highlight rim
        dc.DrawRoundedRectangle(null, rimPen, new Rect(x, y, cw, ch), radius, radius);

        // Left & Right Analog Sticks + D-Pad buttons
        var lx = x + joyW * 0.5;
        var rx = x + cw - joyW * 0.5;
        DrawStick(dc, new Point(lx, y + ch * 0.32), ch * 0.095, stickOuter, stickInner);
        DrawButtons(dc, new Point(lx, y + ch * 0.66), ch * 0.085, stickInner);
        DrawButtons(dc, new Point(rx, y + ch * 0.34), ch * 0.085, stickInner);
        DrawStick(dc, new Point(rx, y + ch * 0.66), ch * 0.095, stickOuter, stickInner);

        dc.Pop();
    }

    private static void DrawStick(DrawingContext dc, Point center, double r, Brush outer, Brush inner)
    {
        dc.DrawEllipse(outer, new Pen(new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)), 0.8), center, r, r);
        dc.DrawEllipse(inner, null, center, r * 0.65, r * 0.65);
    }

    private static void DrawButtons(DrawingContext dc, Point center, double spread, Brush fill)
    {
        var r = Math.Max(2.2, spread * 0.32);
        dc.DrawEllipse(fill, null, new Point(center.X - spread, center.Y), r, r);
        dc.DrawEllipse(fill, null, new Point(center.X + spread, center.Y), r, r);
        dc.DrawEllipse(fill, null, new Point(center.X, center.Y - spread), r, r);
        dc.DrawEllipse(fill, null, new Point(center.X, center.Y + spread), r, r);
    }
}
