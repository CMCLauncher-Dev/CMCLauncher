// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（partial）：控件外观设置部分，用于调整界面控件的显示样式。
//
// Main  window  (partial):  the  control  appearance  settings,  for 
// adjusting  the  display  style  of  UI  controls.
// ============================================================================

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Styling;

namespace CMCLauncher.Avalonia.Views;

public sealed partial class MainWindow
{
    // 控件表面背景色（浅灰），用于自定义外观下的输入控件。
    // Control surface background color (light gray) for input controls in custom appearance.
    readonly SolidColorBrush controlSurfaceBrush = new(Color.Parse("#F1F2F5"));

    // 为对话框应用与主窗口一致的主题与外观设置。
    // Applies the same theme and appearance settings as the main window to a dialog.
    void PrepareDialog(Window dialog)
    {
        dialog.RequestedThemeVariant = ActualThemeVariant;
        dialog.Background = surfaceBrush;
        dialog.Foreground = textBrush;
        dialog.FontFamily = FontFamily;
        dialog.FontSize = FontSize;
        dialog.Classes.Set(
            "custom-appearance",
            session.Store.Config.Settings.ColorPreset != "native"
        );
        ConfigureControlAppearance(dialog.Styles);
    }

    // 为指定样式表（默认为主窗口样式表）注册自定义外观的控件样式，
    // 统一 TextBox / ComboBox / NumericUpDown 的背景、边框、圆角等。
    // Registers custom-appearance control styles on the given style collection
    // (defaults to the main window styles), unifying background, border,
    // and corner radius for TextBox / ComboBox / NumericUpDown.
    void ConfigureControlAppearance(Styles? target = null)
    {
        foreach (
            var selector in new Func<Selector?, Selector>[]
            {
                s => s.Class("custom-appearance").Descendant().OfType<TextBox>(),
                s => s.Class("custom-appearance").Descendant().OfType<ComboBox>(),
                s => s.Class("custom-appearance").Descendant().OfType<NumericUpDown>(),
            }
        )
            (target ?? Styles).Add(
                new Style(selector)
                {
                    Setters =
                    {
                        new Setter(TemplatedControl.BackgroundProperty, controlSurfaceBrush),
                        new Setter(TemplatedControl.BorderBrushProperty, borderBrush),
                        new Setter(TemplatedControl.ForegroundProperty, textBrush),
                        new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(6)),
                        new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(1)),
                    },
                }
            );
    }
}
