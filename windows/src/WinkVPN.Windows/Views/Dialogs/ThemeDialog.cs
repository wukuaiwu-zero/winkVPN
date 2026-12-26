using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using WinkVPN.Core.Server;
using WinkVPN.Windows.Themes;
using WinkVPN.Windows.ViewModels;
using Button = System.Windows.Controls.Button;
using Orientation = System.Windows.Controls.Orientation;

namespace WinkVPN.Windows.Views.Dialogs;

public sealed class ThemeDialog : DialogWindow
{
    private readonly MainViewModel _vm;
    private readonly UniformGrid _grid = new() { Columns = 2 };
    private int _saveVersion;

    public ThemeDialog(MainViewModel vm)
        : base("选择主题", "纯原生 WPF 实时换肤", width: 560, maxHeight: 620, toastSource: vm)
    {
        _vm = vm;
        BodyPanel.Children.Add(_grid);
        BodyPanel.Children.Add(MakeHint("主题偏好保存在本地 settings.json，与 Win11 DWM 标题栏及托盘菜单自动同步。", topMargin: 10, bottomMargin: 0));
        BuildChoices();
    }

    private void BuildChoices()
    {
        _grid.Children.Clear();
        var current = ThemeManager.CurrentThemeKey;

        _grid.Children.Add(MakeThemeTile("system", "跟随系统", "自动匹配 Windows 深浅色",
            ["#121D2C", "#F5F6FB", "#5BE6C8", "#484AD1"], current == "system"));

        foreach (var t in ThemeManager.AllThemes)
        {
            _grid.Children.Add(MakeThemeTile(t.Key, t.Name, t.Subtitle,
                [t.Bg, t.HeroMid, t.Accent, t.JoyLeft, t.JoyRight], current == t.Key));
        }
    }

    private Button MakeThemeTile(string key, string name, string subtitle, string[] swatches, bool active)
    {
        var inner = new StackPanel();
        var swatchRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        foreach (var hex in swatches)
        {
            var dot = new Border
            {
                Width = 16,
                Height = 16,
                CornerRadius = new CornerRadius(8),
                Margin = new Thickness(0, 0, 6, 0),
                Background = new SolidColorBrush(ThemeManager.ParseColor(hex)),
                BorderThickness = new Thickness(1),
            };
            dot.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
            swatchRow.Children.Add(dot);
        }
        inner.Children.Add(swatchRow);

        var title = new TextBlock
        {
            Text = active ? $"{name}  ✓" : name,
            FontSize = 13.5,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 2),
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, active ? "AccentBrush" : "InkBrush");
        inner.Children.Add(title);

        var sub = new TextBlock
        {
            Text = subtitle,
            FontSize = 11.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        sub.SetResourceReference(TextBlock.ForegroundProperty, "DimBrush");
        inner.Children.Add(sub);

        var btn = new Button
        {
            Margin = new Thickness(4),
            Content = inner,
            HorizontalContentAlignment = System.Windows.HorizontalAlignment.Left,
        };
        btn.SetResourceReference(StyleProperty, "KpiCardButton");
        if (active)
        {
            btn.SetResourceReference(BorderBrushProperty, "AccentBrush");
            btn.SetResourceReference(BackgroundProperty, "AccentTintBrush");
        }

        btn.Click += async (_, _) =>
        {
            var ver = Interlocked.Increment(ref _saveVersion);
            ThemeManager.Apply(key);
            BuildChoices();
            try
            {
                var updated = await _vm.Controller.UpdateSettingsAsync(new SettingsUpdateRequest { Theme = key }, isLocal: true);
                if (Volatile.Read(ref _saveVersion) == ver)
                    _vm.ApplyStatus(updated);
            }
            catch (Exception ex)
            {
                _vm.ShowToast(ex.Message);
            }
        };
        return btn;
    }
}
