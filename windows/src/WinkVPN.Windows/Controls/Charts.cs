using System.Windows;
using System.Windows.Media;
using WinkVPN.Core.Models;
using WinkVPN.Windows.Themes;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace WinkVPN.Windows.Controls;

/// <summary>
/// Native WPF 60-second console throughput chart rendered directly via DrawingContext.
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

    public ThroughputChartControl()
    {
        ThemeManager.ThemeChanged += _ => Dispatcher.InvokeAsync(InvalidateVisual);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w < 10 || h < 10) return;

        var spec = ThemeManager.ActiveSpec;
        var gridPen = new Pen(new SolidColorBrush(Color.FromArgb(75, 160, 175, 195)), 0.8) { DashStyle = DashStyles.Dash };
        dc.DrawLine(gridPen, new Point(0, h * 0.2), new Point(w, h * 0.2));
        dc.DrawLine(gridPen, new Point(0, h * 0.55), new Point(w, h * 0.55));
        dc.DrawLine(gridPen, new Point(0, h - 1), new Point(w, h - 1));

        var list = Samples;
        if (list is null || list.Count < 2) return;

        var peak = Math.Max(64 * 1024L, list.Max(s => Math.Max(s.Down, s.Up)));
        var downColor = ThemeManager.ParseColor(spec.Accent);
        var upColor = ThemeManager.ParseColor(spec.JoyRight);

        DrawSeries(dc, list, w, h, peak, s => s.Down, downColor, fillArea: true);
        DrawSeries(dc, list, w, h, peak, s => s.Up, upColor, fillArea: false);
    }

    private static void DrawSeries(DrawingContext dc, IReadOnlyList<TrafficSample> list, double w, double h, long peak, Func<TrafficSample, long> valueSelector, Color color, bool fillArea)
    {
        var strokeGeo = new StreamGeometry();
        var areaGeo = fillArea ? new StreamGeometry() : null;

        using (var sg = strokeGeo.Open())
        {
            StreamGeometryContext? ag = areaGeo?.Open();
            try
            {
                var step = w / Math.Max(1, list.Count - 1);
                var open = false;
                double lastX = 0;

                for (var i = 0; i < list.Count; i++)
                {
                    var gap = i > 0 && (list[i].At - list[i - 1].At) > 3500;
                    var x = i * step;
                    var ratio = Math.Clamp((double)valueSelector(list[i]) / peak, 0, 1);
                    var y = h - 3 - ratio * (h - 7);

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
            var fill = new LinearGradientBrush(
                Color.FromArgb(75, color.R, color.G, color.B),
                Color.FromArgb(0, color.R, color.G, color.B),
                new Point(0, 0), new Point(0, 1));
            dc.DrawGeometry(fill, null, areaGeo);
        }

        var pen = new Pen(new SolidColorBrush(color), fillArea ? 1.8 : 1.2)
        {
            LineJoin = PenLineJoin.Round,
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
        };
        dc.DrawGeometry(null, pen, strokeGeo);
    }
}

/// <summary>
/// Native WPF 60-point RTT & loss sparkline rendered directly via DrawingContext.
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

    public LinkSparklineControl()
    {
        ThemeManager.ThemeChanged += _ => Dispatcher.InvokeAsync(InvalidateVisual);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w < 10 || h < 10) return;

        var pts = Points;
        if (pts is null || pts.Count == 0) return;

        var spec = ThemeManager.ActiveSpec;
        var peak = Math.Max(50L, pts.Max(p => p.RttMs));
        var step = w / Math.Max(1, pts.Count - 1);

        var rttGeo = new StreamGeometry();
        using (var g = rttGeo.Open())
        {
            var started = false;
            for (var i = 0; i < pts.Count; i++)
            {
                if (!pts[i].Ok) { started = false; continue; }
                var x = i * step;
                var y = h - 3 - Math.Clamp((double)pts[i].RttMs / peak, 0, 1) * (h - 6);
                if (!started) { g.BeginFigure(new Point(x, y), false, false); started = true; }
                else g.LineTo(new Point(x, y), true, true);
            }
        }
        rttGeo.Freeze();

        var lossGeo = new StreamGeometry();
        using (var g = lossGeo.Open())
        {
            for (var i = 0; i < pts.Count; i++)
            {
                var x = i * step;
                var y = h - 3 - Math.Clamp(pts[i].LossRate / 100.0, 0, 1) * (h - 6);
                if (i == 0) g.BeginFigure(new Point(x, y), false, false);
                else g.LineTo(new Point(x, y), true, true);
            }
        }
        lossGeo.Freeze();

        dc.DrawGeometry(null, new Pen(new SolidColorBrush(ThemeManager.ParseColor(spec.Danger)), 1.2) { DashStyle = DashStyles.Dot }, lossGeo);
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(ThemeManager.ParseColor(spec.Ok)), 1.8) { LineJoin = PenLineJoin.Round }, rttGeo);
    }
}
