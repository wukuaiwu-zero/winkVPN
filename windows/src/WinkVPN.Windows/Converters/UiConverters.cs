using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;

namespace WinkVPN.Windows.Converters;

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var flag = value is bool b && b;
        if (parameter is string s && s.Equals("Invert", StringComparison.OrdinalIgnoreCase))
            flag = !flag;
        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is Visibility v && v == Visibility.Visible;
}

public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is bool b ? !b : true;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is bool b ? !b : false;
}

public sealed class BoolToActiveTagConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is bool b && b ? "Active" : null;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class SelectedNodeBorderBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var selected = value is bool b && b;
        var res = System.Windows.Application.Current?.Resources;
        if (res is null) return Brushes.Transparent;
        return selected
            ? (res["AccentBrush"] as Brush ?? Brushes.Teal)
            : (res["LineBrush"] as Brush ?? Brushes.Gray);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class SelectedNodeBgConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var selected = value is bool b && b;
        var res = System.Windows.Application.Current?.Resources;
        if (res is null) return Brushes.Transparent;
        return selected
            ? (res["AccentTintBrush"] as Brush ?? Brushes.Transparent)
            : (res["PanelAltBrush"] as Brush ?? Brushes.Transparent);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class DelayStateBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var state = value as string ?? "idle";
        var res = System.Windows.Application.Current?.Resources;
        if (res is null) return Brushes.Gray;
        return state switch
        {
            "ok" => res["OkBrush"] as Brush ?? Brushes.MediumAquamarine,
            "error" => res["DangerBrush"] as Brush ?? Brushes.IndianRed,
            "pending" => res["WarnBrush"] as Brush ?? Brushes.Goldenrod,
            _ => res["DimBrush"] as Brush ?? Brushes.Gray,
        };
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class NoticeBgConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var blocking = value is bool b && b;
        var res = System.Windows.Application.Current?.Resources;
        if (res is null) return Brushes.Transparent;
        return blocking
            ? (res["DangerTintBrush"] as Brush ?? Brushes.Transparent)
            : (res["AccentTintBrush"] as Brush ?? Brushes.Transparent);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class NoticeFgConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var blocking = value is bool b && b;
        var res = System.Windows.Application.Current?.Resources;
        if (res is null) return Brushes.White;
        return blocking
            ? (res["DangerBrush"] as Brush ?? Brushes.IndianRed)
            : (res["InkBrush"] as Brush ?? Brushes.White);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
