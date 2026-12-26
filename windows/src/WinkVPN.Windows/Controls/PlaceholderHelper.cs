using System.Windows;
using System.Windows.Controls;

namespace WinkVPN.Windows.Controls;

public static class PlaceholderHelper
{
    public static readonly DependencyProperty PlaceholderProperty =
        DependencyProperty.RegisterAttached(
            "Placeholder",
            typeof(string),
            typeof(PlaceholderHelper),
            new FrameworkPropertyMetadata("", OnPlaceholderChanged));

    public static readonly DependencyProperty HasPasswordProperty =
        DependencyProperty.RegisterAttached(
            "HasPassword",
            typeof(bool),
            typeof(PlaceholderHelper),
            new FrameworkPropertyMetadata(false));

    public static string GetPlaceholder(DependencyObject obj) => (string)obj.GetValue(PlaceholderProperty);
    public static void SetPlaceholder(DependencyObject obj, string value) => obj.SetValue(PlaceholderProperty, value);

    public static bool GetHasPassword(DependencyObject obj) => (bool)obj.GetValue(HasPasswordProperty);
    public static void SetHasPassword(DependencyObject obj, bool value) => obj.SetValue(HasPasswordProperty, value);

    private static void OnPlaceholderChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is PasswordBox pb)
        {
            pb.PasswordChanged -= OnPasswordChanged;
            pb.PasswordChanged += OnPasswordChanged;
            SetHasPassword(pb, pb.Password.Length > 0);
        }
    }

    private static void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (sender is PasswordBox pb)
            SetHasPassword(pb, pb.Password.Length > 0);
    }
}
