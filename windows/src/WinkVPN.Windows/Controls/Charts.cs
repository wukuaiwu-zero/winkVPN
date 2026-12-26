using System.Windows;
using System.Windows.Media;
using WinkVPN.Core.Models;
using WinkVPN.Windows.Themes;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace WinkVPN.Windows.Controls;

/// <summary>
/// Native WPF 60-second console throughput chart rendered directly via DrawingContext
/// with cached frozen theme brushes &amp; pens for zero-overhead live redraws.
/// </summary>
public sealed class ThroughputChartControl : FrameworkElement
{
    public static readonly DependencyProperty SamplesProperty =
        DependencyProperty.Register(nameof(Samples), typeof(IReadOnlyList<TrafficSample>), typeof(ThroughputChartControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<TrafficSample>? Samples
    {
        get => (IReadOnlyList<TrafficSample>?)GetValue(SamplesProperty);
        set => SetValue(SamplesProperty, value);
    }

    private static readonly Pen GridPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(75, 160, 175, 195))), 0.8) { DashStyle = DashStyles.Dash });

    private ThemeSpec? _cachedSpec;
    private Pen? _downPen;
    private Pen? _upPen;
    private LinearGradientBrush? _downFill;

    public ThroughputChartControl()
    {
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

        var downColor = ThemeManager.ParseColor(spec.Accent);
        var upColor = ThemeManager.ParseColor(spec.JoyRight);

        _downFill = Freeze(new LinearGradientBrush(
            Color.FromArgb(75, downColor.R, downColor.G, downColor.B),
            Color.FromArgb(0, downColor.R, downColor.G, downColor.B),
            new Point(0, 0), new Point(0, 1)));

        _downPen = Freeze(new Pen(Freeze(new SolidColorBrush(downColor)), 1.8)
        {
            LineJoin = PenLineJoin.Round,
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
        });

        _upPen = Freeze(new Pen(Freeze(new SolidColorBrush(upColor)), 1.2)
        {
            LineJoin = PenLineJoin.Round,
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
        });
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w < 10 || h < 10) return;

        dc.DrawLine(GridPen, new Point(0, h * 0.2), new Point(w, h * 0.2));
        dc.DrawLine(GridPen, new Point(0, h * 0.55), new Point(w, h * 0.55));
        dc.DrawLine(GridPen, new Point(0, h - 1), new Point(w, h - 1));

        var list = Samples;
        if (list is null || list.Count < 2) return;

        EnsureThemeCache(ThemeManager.ActiveSpec);

        long peak = 64 * 1024L;
        for (var i = 0; i < list.Count; i++)
        {
            var s = list[i];
            if (s.Down > peak) peak = s.Down;
            if (s.Up > peak) peak = s.Up;
        }

        DrawSeries(dc, list, w, h, peak, isDown: true, _downPen!, _downFill);
        DrawSeries(dc, list, w, h, peak, isDown: false, _upPen!, fillBrush: null);
    }

    private static void DrawSeries(
        DrawingContext dc,
        IReadOnlyList<TrafficSample> list,
        double w,
        double h,
        long peak,
        bool isDown,
        Pen pen,
        LinearGradientBrush? fillBrush)
    {
        var strokeGeo = new StreamGeometry();
        var areaGeo = fillBrush is not null ? new StreamGeometry() : null;

        using (var sg = strokeGeo.Open())
        {
            StreamGeometryContext? ag = areaGeo?.Open();
            try
            {
                var step = w / Math.Max(1, list.Count - 1);
                var open = false;
                double lastX = 0;
                var invPeak = 1.0 / peak;
                var plotH = h - 7;

                for (var i = 0; i < list.Count; i++)
                {
                    var sample = list[i];
                    var gap = i > 0 && (sample.At - list[i - 1].At) > 3500;
                    var x = i * step;
                    var val = isDown ? sample.Down : sample.Up;
                    var ratio = Math.Clamp(val * invPeak, 0, 1);
                    var y = h - 3 - ratio * plotH;

                    if (gap && open)
                    {
                        ag?.LineTo(new Point(lastX, h - 1), false, false);
                        open = false;
                    }

                    if (!open)
                    {
                        sg.BeginFigure(new Point(x, y), false, false);
                        ag?.BeginFigure(new Point(x, h - 1), true, true);
                        ag?.LineTo(new Point(x, y), false, false);
                        open = true;
                    }
                    else
                    {
                        sg.LineTo(new Point(x, y), true, true);
                        ag?.LineTo(new Point(x, y), false, false);
                    }
                    lastX = x;
                }

                if (open) ag?.LineTo(new Point(lastX, h - 1), false, false);
            }
            finally
            {
                ag?.Close();
            }
        }

        strokeGeo.Freeze();
        if (areaGeo is not null)
        {
            areaGeo.Freeze();
            dc.DrawGeometry(fillBrush, null, areaGeo);
        }

        dc.DrawGeometry(null, pen, strokeGeo);
    }

    private static T Freeze<T>(T freezable) where T : Freezable
    {
        if (freezable.CanFreeze) freezable.Freeze();
        return freezable;
    }
}

/// <summary>
/// Native WPF 60-point RTT &amp; loss sparkline rendered directly via DrawingContext
/// with cached frozen theme pens.
/// </summary>
public sealed class LinkSparklineControl : FrameworkElement
{
    public static readonly DependencyProperty PointsProperty =
        DependencyProperty.Register(nameof(Points), typeof(IReadOnlyList<HealthPoint>), typeof(LinkSparklineControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<HealthPoint>? Points
    {
        get => (IReadOnlyList<HealthPoint>?)GetValue(PointsProperty);
        set => SetValue(PointsProperty, value);
    }

    private ThemeSpec? _cachedSpec;
    private Pen? _rttPen;
    private System.Windows.Media.Brush? _rttBrush;
    private Pen? _lossPen;

    public LinkSparklineControl()
    {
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

        _lossPen = Freeze(new Pen(Freeze(new SolidColorBrush(ThemeManager.ParseColor(spec.Danger))), 1.2) { DashStyle = DashStyles.Dot });
        _rttBrush = Freeze(new SolidColorBrush(ThemeManager.ParseColor(spec.Ok)));
        _rttPen = Freeze(new Pen(_rttBrush, 1.8) { LineJoin = PenLineJoin.Round });
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w < 10 || h < 10) return;

        var pts = Points;
        if (pts is null || pts.Count == 0) return;

        EnsureThemeCache(ThemeManager.ActiveSpec);

        long peak = 50L;
        for (var i = 0; i < pts.Count; i++)
            if (pts[i].RttMs > peak) peak = pts[i].RttMs;

        var step = w / Math.Max(1, pts.Count - 1);
        var invPeak = 1.0 / peak;
        var plotH = h - 6;

        var rttGeo = new StreamGeometry();
        List<Point>? isolatedPoints = null;
        using (var g = rttGeo.Open())
        {
            var started = false;
            var runLen = 0;
            Point lastPt = default;
            for (var i = 0; i < pts.Count; i++)
            {
                if (!pts[i].Ok)
                {
                    if (runLen == 1) (isolatedPoints ??= []).Add(lastPt);
                    started = false;
                    runLen = 0;
                    continue;
                }
                var x = pts.Count == 1 ? w * 0.5 : i * step;
                var y = h - 3 - Math.Clamp(pts[i].RttMs * invPeak, 0, 1) * plotH;
                lastPt = new Point(x, y);
                if (!started) { g.BeginFigure(lastPt, false, false); started = true; runLen = 1; }
                else { g.LineTo(lastPt, true, true); runLen++; }
            }
            if (runLen == 1) (isolatedPoints ??= []).Add(lastPt);
        }
        rttGeo.Freeze();

        var lossGeo = new StreamGeometry();
        using (var g = lossGeo.Open())
        {
            for (var i = 0; i < pts.Count; i++)
            {
                var x = pts.Count == 1 ? w * 0.5 : i * step;
                var y = h - 3 - Math.Clamp(pts[i].LossRate * 0.01, 0, 1) * plotH;
                if (i == 0) g.BeginFigure(new Point(x, y), false, false);
                else g.LineTo(new Point(x, y), true, true);
            }
        }
        lossGeo.Freeze();

        dc.DrawGeometry(null, _lossPen, lossGeo);
        dc.DrawGeometry(null, _rttPen, rttGeo);
        if (isolatedPoints is not null)
        {
            foreach (var p in isolatedPoints)
                dc.DrawEllipse(_rttBrush, null, p, 2.2, 2.2);
        }
    }

    private static T Freeze<T>(T freezable) where T : Freezable
    {
        if (freezable.CanFreeze) freezable.Freeze();
        return freezable;
    }
}
