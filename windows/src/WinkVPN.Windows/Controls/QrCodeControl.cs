using System.Collections;
using System.Windows;
using System.Windows.Media;
using QRCoder;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Point = System.Windows.Point;
using Rect = System.Windows.Rect;

namespace WinkVPN.Windows.Controls;

/// <summary>
/// Pure native WPF QR Code control rendered pixel-sharply via a single cached frozen StreamGeometry.
/// Eliminates repeated Reed-Solomon QR encoding and hundreds of per-module DrawRectangle calls.
/// </summary>
public sealed class QrCodeControl : FrameworkElement
{
    public static readonly DependencyProperty ContentTextProperty =
        DependencyProperty.Register(nameof(ContentText), typeof(string), typeof(QrCodeControl),
            new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender, OnContentChanged));

    public string ContentText
    {
        get => (string)GetValue(ContentTextProperty);
        set => SetValue(ContentTextProperty, value);
    }

    private static readonly Brush DarkBrush = CreateFrozenDarkBrush();

    private List<BitArray>? _matrix;
    private StreamGeometry? _cachedGeo;
    private double _cachedW;
    private double _cachedH;

    private static Brush CreateFrozenDarkBrush()
    {
        var b = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x11, 0x16, 0x26));
        b.Freeze();
        return b;
    }

    private static void OnContentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ctrl = (QrCodeControl)d;
        ctrl.RebuildMatrix(e.NewValue as string ?? "");
    }

    private void RebuildMatrix(string text)
    {
        _cachedGeo = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            _matrix = null;
            return;
        }
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        _matrix = data.ModuleMatrix;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        var side = Math.Min(w, h);
        if (side < 20 || _matrix is null || _matrix.Count == 0) return;

        var ox = (w - side) * 0.5;
        var oy = (h - side) * 0.5;
        dc.DrawRoundedRectangle(Brushes.White, null, new Rect(ox, oy, side, side), 12, 12);

        if (_cachedGeo is null || Math.Abs(_cachedW - w) > 0.1 || Math.Abs(_cachedH - h) > 0.1)
        {
            _cachedW = w;
            _cachedH = h;
            _cachedGeo = BuildModulesGeometry(_matrix, ox, oy, side);
        }

        dc.DrawGeometry(DarkBrush, null, _cachedGeo);
    }

    private static StreamGeometry BuildModulesGeometry(List<BitArray> matrix, double ox, double oy, double side)
    {
        var n = matrix.Count;
        const double pad = 10.0;
        var cell = (side - pad * 2) / n;
        var size = cell + 0.35;

        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            for (var r = 0; r < n; r++)
            {
                var row = matrix[r];
                var y0 = oy + pad + r * cell;
                var y1 = y0 + size;
                for (var c = 0; c < n; c++)
                {
                    if (!row[c]) continue;
                    // Merge horizontally adjacent dark modules into a single quad for fewer vertices
                    var startC = c;
                    while (c + 1 < n && row[c + 1]) c++;
                    var x0 = ox + pad + startC * cell;
                    var x1 = ox + pad + c * cell + size;

                    g.BeginFigure(new Point(x0, y0), isFilled: true, isClosed: true);
                    g.LineTo(new Point(x1, y0), isStroked: false, isSmoothJoin: false);
                    g.LineTo(new Point(x1, y1), isStroked: false, isSmoothJoin: false);
                    g.LineTo(new Point(x0, y1), isStroked: false, isSmoothJoin: false);
                }
            }
        }
        geo.Freeze();
        return geo;
    }
}
