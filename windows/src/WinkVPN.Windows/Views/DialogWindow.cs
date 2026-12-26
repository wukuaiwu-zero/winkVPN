using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shell;
using WinkVPN.Windows.Themes;
using WinkVPN.Windows.ViewModels;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Orientation = System.Windows.Controls.Orientation;

namespace WinkVPN.Windows.Views;

/// <summary>
/// Shared themed native WPF modal dialog with Windows 11 DWM rounded corners,
/// work-area height clamping, bubbling Escape handling (lets open ComboBox close first),
/// and an in-dialog floating Toast overlay so errors/confirmations are never obscured.
/// </summary>
public abstract class DialogWindow : Window
{
    protected readonly StackPanel BodyPanel;
    protected readonly StackPanel FooterPanel;
    private readonly Border _footerBorder;
    private readonly Border _toastBorder;
    private readonly TextBlock _toastText;
    private readonly TextBlock _titleBlock;
    private readonly TextBlock _subtitleBlock;
    private MainViewModel? _toastSource;

    protected DialogWindow(string title, string? subtitle = null, double width = 560, double maxHeight = 720, MainViewModel? toastSource = null)
    {
        var workHeight = SystemParameters.WorkArea.Height;
        var clampedMaxHeight = workHeight > 200
            ? Math.Min(maxHeight, Math.Max(420, workHeight - 40))
            : maxHeight;
        var workWidth = SystemParameters.WorkArea.Width;
        var clampedWidth = workWidth > 300
            ? Math.Min(width, Math.Max(420, workWidth - 40))
            : width;

        Title = title;
        Width = clampedWidth;
        MaxHeight = clampedMaxHeight;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStyle = WindowStyle.SingleBorderWindow;
        SetResourceReference(BackgroundProperty, "BgBrush");
        SetResourceReference(ForegroundProperty, "InkBrush");
        SetResourceReference(FontFamilyProperty, "UiFont");

        // CornerRadius=0 + GlassFrameThickness=(0,0,0,1) preserves Win11 DWM hardware rounded corners & drop shadow.
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 46,
            CornerRadius = new CornerRadius(0),
            GlassFrameThickness = new Thickness(0, 0, 0, 1),
            ResizeBorderThickness = new Thickness(0),
            UseAeroCaptionButtons = false,
        });

        SourceInitialized += (_, _) => ThemeManager.ApplyWindowDwm(this);
        // Bubbling KeyDown lets open ComboBox / TextBox handle Escape before closing the dialog.
        KeyDown += OnDialogKeyDown;
        Closed += OnDialogClosed;

        var root = new Border
        {
            BorderThickness = new Thickness(1),
        };
        root.SetResourceReference(Border.BackgroundProperty, "BgBrush");
        root.SetResourceReference(Border.BorderBrushProperty, "LineBrush");

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(48) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Title bar
        var header = new Grid { Margin = new Thickness(18, 0, 10, 0) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _titleBlock = new TextBlock
        {
            Text = title,
            FontSize = 15,
            FontWeight = FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _titleBlock.SetResourceReference(TextBlock.ForegroundProperty, "InkBrush");
        titleStack.Children.Add(_titleBlock);

        _subtitleBlock = new TextBlock
        {
            Text = subtitle ?? "",
            FontSize = 12,
            Margin = new Thickness(8, 1, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = string.IsNullOrEmpty(subtitle) ? Visibility.Collapsed : Visibility.Visible,
        };
        _subtitleBlock.SetResourceReference(TextBlock.ForegroundProperty, "DimBrush");
        titleStack.Children.Add(_subtitleBlock);
        header.Children.Add(titleStack);

        var closeBtn = new Button
        {
            Content = "✕",
            ToolTip = "关闭 (Esc)",
            VerticalAlignment = VerticalAlignment.Center,
        };
        closeBtn.SetResourceReference(StyleProperty, "CloseTitleButton");
        WindowChrome.SetIsHitTestVisibleInChrome(closeBtn, true);
        closeBtn.Click += (_, _) => Close();
        Grid.SetColumn(closeBtn, 1);
        header.Children.Add(closeBtn);

        var headerBorder = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = header };
        headerBorder.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        grid.Children.Add(headerBorder);

        // Scrollable Body
        BodyPanel = new StackPanel { Margin = new Thickness(18, 14, 18, 14) };
        var scroller = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = Math.Max(200, clampedMaxHeight - 120),
            Content = BodyPanel,
        };
        Grid.SetRow(scroller, 1);
        grid.Children.Add(scroller);

        // Footer
        FooterPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(18, 10, 18, 14),
        };
        _footerBorder = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = FooterPanel,
            Visibility = Visibility.Collapsed,
        };
        _footerBorder.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        Grid.SetRow(_footerBorder, 2);
        grid.Children.Add(_footerBorder);

        // In-dialog floating toast overlay (never obscured behind modal dialog)
        _toastText = new TextBlock
        {
            FontSize = 12.5,
            FontWeight = FontWeights.Medium,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = Math.Max(240, clampedWidth - 72),
        };
        _toastText.SetResourceReference(TextBlock.ForegroundProperty, "InkBrush");

        _toastBorder = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 8, 14, 8),
            Margin = new Thickness(16, 0, 16, 14),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
            Child = _toastText,
        };
        _toastBorder.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        _toastBorder.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
        Grid.SetRow(_toastBorder, 1);
        Grid.SetRowSpan(_toastBorder, 2);
        grid.Children.Add(_toastBorder);

        root.Child = grid;
        Content = root;

        if (toastSource is not null)
            AttachToastSource(toastSource);
    }

    protected void AddFooterButton(UIElement element)
    {
        FooterPanel.Children.Add(element);
        _footerBorder.Visibility = Visibility.Visible;
    }

    protected void AttachToastSource(MainViewModel vm)
    {
        if (_toastSource is not null)
            _toastSource.PropertyChanged -= OnToastSourceChanged;
        _toastSource = vm;
        _toastSource.PropertyChanged += OnToastSourceChanged;
    }

    private void OnToastSourceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(MainViewModel.ToastText) or nameof(MainViewModel.HasToast)))
            return;
        Dispatcher.InvokeAsync(() =>
        {
            var text = _toastSource?.ToastText ?? "";
            _toastText.Text = text;
            _toastBorder.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        });
    }

    private void OnDialogClosed(object? sender, EventArgs e)
    {
        if (_toastSource is not null)
        {
            _toastSource.PropertyChanged -= OnToastSourceChanged;
            _toastSource = null;
        }
    }

    private void OnDialogKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !e.Handled)
        {
            e.Handled = true;
            Close();
        }
    }

    protected static TextBlock MakeSectionHeader(string text, double topMargin = 14)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = 13.5,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, topMargin, 0, 8),
        };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "InkBrush");
        return tb;
    }

    protected static TextBlock MakeHint(string text, double topMargin = 4, double bottomMargin = 6)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, topMargin, 0, bottomMargin),
        };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "DimBrush");
        return tb;
    }

    protected static Border MakeCard(UIElement child, double bottomMargin = 10)
    {
        var b = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 12, 14, 12),
            Margin = new Thickness(0, 0, 0, bottomMargin),
            Child = child,
        };
        b.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        b.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        return b;
    }

    protected static Button MakeButton(string text, string styleKey = "GhostButton", double leftMargin = 0)
    {
        var b = new Button
        {
            Content = text,
            Margin = new Thickness(leftMargin, 0, 0, 0),
        };
        b.SetResourceReference(StyleProperty, styleKey);
        return b;
    }

    protected static Grid MakeLabeledRow(string label, UIElement control, double bottomMargin = 8)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, bottomMargin) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var tb = new TextBlock
        {
            Text = label,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "DimBrush");
        g.Children.Add(tb);

        Grid.SetColumn(control, 1);
        g.Children.Add(control);
        return g;
    }
}
