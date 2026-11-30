using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace CMCLauncher.Avalonia.Views;

public sealed partial class MainWindow
{
    Control LinuxWindowCaption()
    {
        var caption = new Grid { ColumnDefinitions = new("*,Auto,Auto,Auto") };
        var dragArea = new Border
        {
            Background = Brushes.Transparent,
            Padding = new Thickness(16, 0),
            Child = new TextBlock
            {
                Text = Title,
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 12,
            },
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
