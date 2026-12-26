using System.Windows;
using System.Windows.Media;
using QRCoder;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Rect = System.Windows.Rect;

namespace WinkVPN.Windows.Controls;

/// <summary>
/// Pure native WPF QR Code control rendered pixel-sharply via DrawingContext.
/// </summary>
public sealed class QrCodeControl : FrameworkElement
{
    public static readonly DependencyProperty ContentTextProperty =
        DependencyProperty.Register(nameof(ContentText), typeof(string), typeof(QrCodeControl),
            new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));

    public string ContentText
    {
        get => (string)GetValue(ContentTextProperty);
        set => SetValue(ContentTextProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        var side = Math.Min(w, h);
        if (side < 20 || string.IsNullOrWhiteSpace(ContentText)) return;

        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(ContentText, QRCodeGenerator.ECCLevel.M);
        var matrix = data.ModuleMatrix;
        var n = matrix.Count;
        if (n == 0) return;

        var ox = (w - side) * 0.5;
        var oy = (h - side) * 0.5;
        dc.DrawRoundedRectangle(Brushes.White, null, new Rect(ox, oy, side, side), 12, 12);

        var pad = 10.0;
        var cell = (side - pad * 2) / n;
        Brush dark = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x11, 0x16, 0x26));

        for (var r = 0; r < n; r++)
        {
            var row = matrix[r];
            for (var c = 0; c < n; c++)
            {
                if (row[c])
                {
                    dc.DrawRectangle(dark, null, new Rect(ox + pad + c * cell, oy + pad + r * cell, cell + 0.35, cell + 0.35));
                }
            }
        }
    }
}
