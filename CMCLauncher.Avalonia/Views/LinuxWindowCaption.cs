// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（partial）：Linux  窗口标题栏部分，为  Linux  平台提供自定义窗口标题栏。
//
// Main  window  (partial):  the  Linux  window  caption,  providing  a  custom 
// window  title  bar  for  the  Linux  platform.
// ============================================================================

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace CMCLauncher.Avalonia.Views;

public sealed partial class MainWindow
{
    static readonly Uri LinuxLauncherIconUri = new("avares://CMCLauncher.Avalonia/assets/linux/cmclauncher.png");
    Control? linuxCaption;
    readonly Border marketCaptionScrim = new()
    {
        Background = new SolidColorBrush(Color.FromArgb(153, 0, 0, 0)), IsVisible = false, IsHitTestVisible = false
    };
    readonly Border marketCaptionSurface = new()
    {
        IsVisible = false, IsHitTestVisible = false
    };

    private void SetMarketCaption(bool visible)
    {
        marketCaptionScrim.IsVisible = marketCaptionSurface.IsVisible = visible;
        marketCaptionSurface.Background = drawerSurfaceBrush;
    }

    void ApplyLinuxTitleBar()
    {
        if (linuxCaption == null)
            return;

        var useSystemTitleBar = session.Store.Config.Settings.LinuxUseSystemTitleBar;
        SystemDecorations = useSystemTitleBar ? SystemDecorations.Full : SystemDecorations.BorderOnly;
        linuxCaption.IsVisible = !useSystemTitleBar;
    }

    Control LinuxWindowCaption()
    {
        var caption = new Grid { ColumnDefinitions = new("*,Auto,Auto,Auto") };
        Grid.SetColumnSpan(marketCaptionScrim, 4);
        Grid.SetColumnSpan(marketCaptionSurface, 4);
        caption.Children.Add(marketCaptionScrim);
        caption.Children.Add(marketCaptionSurface);
        using var iconStream = AssetLoader.Open(LinuxLauncherIconUri);
        var logo = new Bitmap(iconStream);
        Closed += (_, _) => logo.Dispose();
        var brand = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 8,
            Children =
            {
                new Image { Source = logo, Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = Title, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 },
            },
        };
        var dragArea = new Border
        {
            Background = Brushes.Transparent,
            Padding = new Thickness(16, 0),
            Child = brand,
        };
        dragArea.PointerPressed += (_, args) =>
        {
            if (!args.GetCurrentPoint(dragArea).Properties.IsLeftButtonPressed)
                return;
            if (args.ClickCount == 2)
                ToggleMaximized();
            else
                BeginMoveDrag(args);
            args.Handled = true;
        };
        caption.Children.Add(dragArea);

        AddButton(1, "\uE921", "Minimize", () => WindowState = WindowState.Minimized);
        var maximize = AddButton(2, "\uE922", "Maximize", ToggleMaximized);
        AddButton(3, "\uE8BB", "Close", Close);
        PropertyChanged += (_, args) =>
        {
            if (args.Property == WindowStateProperty)
                UpdateMaximizeButton();
        };
        UpdateMaximizeButton();
        return caption;

        void UpdateMaximizeButton()
        {
            var maximized = WindowState == WindowState.Maximized;
            ((TextBlock)maximize.Content!).Text = maximized ? "\uE923" : "\uE922";
            SetLabel(maximize, maximized ? "Restore window" : "Maximize");
        }

        void ToggleMaximized() => WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;

        Button AddButton(int column, string glyph, string label, Action action)
        {
            var icon = IconGlyph(glyph, 10);
            icon.Foreground = textBrush;
            var button = new Button
            {
                Width = 46,
                Height = 32,
                Padding = new Thickness(0),
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(0),
                Background = Brushes.Transparent,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Content = icon,
            };
            SetLabel(button, label);
            button.Click += (_, _) => action();
            Grid.SetColumn(button, column);
            caption.Children.Add(button);
            return button;
        }

        void SetLabel(Button button, string key)
        {
            var label = Ui(key);
            AutomationProperties.SetName(button, label);
            ToolTip.SetTip(button, label);
        }
    }
}