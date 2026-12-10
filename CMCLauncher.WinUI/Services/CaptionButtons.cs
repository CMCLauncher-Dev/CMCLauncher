// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（partial）：标题栏按钮部分，提供自定义窗口标题栏按钮。
//
// Main  window  (partial):  the  caption  buttons  part,  providing  custom 
// window  caption  buttons.
// ============================================================================

using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;
using WinRT.Interop;

namespace CMCLauncher.WinUI;

public sealed partial class MainWindow
{
    void InitializeCaptionButtons()
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter)
            presenter.SetBorderAndTitleBar(true, false);
        SetTitleBar(null);
        CaptionMinimize.Click += (_, _) => (AppWindow.Presenter as OverlappedPresenter)?.Minimize();
        CaptionMaximize.Click += (_, _) =>
        {
            if (AppWindow.Presenter is not OverlappedPresenter window)
                return;
            if (window.State == OverlappedPresenterState.Maximized)
                window.Restore();
            else
                window.Maximize();
        };
        CaptionClose.Click += (_, _) => Close();
        CustomTitleBar.Loaded += (_, _) => SyncTitleBarInputRegions();
        CustomTitleBar.SizeChanged += (_, _) => SyncTitleBarInputRegions();
        TitleDragRegion.SizeChanged += (_, _) => SyncTitleBarInputRegions();
        CaptionButtonInset.SizeChanged += (_, _) => SyncTitleBarInputRegions();
        AppWindow.Changed += (_, _) =>
        {
            RefreshCaptionButtons();
            SyncTitleBarInputRegions();
        };
        RefreshCaptionButtons();
        SyncTitleBarInputRegions();
    }

    void SyncTitleBarInputRegions()
    {
        if (CustomTitleBar.ActualWidth <= 0 || CustomTitleBar.ActualHeight <= 0)
            return;
        var hwnd = WindowNative.GetWindowHandle(this);
        var dpi = GetDpiForWindow(hwnd);
        var scale = CustomTitleBar.XamlRoot?.RasterizationScale ?? dpi / 96.0;
        if (!double.IsFinite(scale) || scale <= 0)
            scale = 1;
        var titleWidth = (int)Math.Ceiling(CustomTitleBar.ActualWidth * scale);
        var titleHeight = (int)Math.Ceiling(CustomTitleBar.ActualHeight * scale);
        var dragWidth = Math.Clamp((int)Math.Floor(TitleDragRegion.ActualWidth * scale), 0, titleWidth);
        var captionWidth = Math.Max(0, titleWidth - dragWidth);
        var maximized = IsZoomed(hwnd);
        var vertical = maximized ? 0 : GetSystemMetricsForDpi(33, dpi) + GetSystemMetricsForDpi(92, dpi);
        var dragTop = Math.Min(vertical, titleHeight);
        var captionTop = maximized ? 0 : Math.Min(vertical, Math.Max(1, (int)Math.Round(4 * scale)));
        try
        {
            var nonClient = InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
            nonClient.ClearAllRegionRects();
            if (dragWidth > 0 && titleHeight > dragTop)
                nonClient.SetRegionRects(
                    NonClientRegionKind.Caption,
                    new[] { new RectInt32(0, dragTop, dragWidth, titleHeight - dragTop) }
                );
            if (captionWidth > 0 && titleHeight > captionTop)
                nonClient.SetRegionRects(
                    NonClientRegionKind.Passthrough,
                    new[] { new RectInt32(dragWidth, captionTop, captionWidth, titleHeight - captionTop) }
                );
        }
        catch
        {
        }
    }

    void RefreshCaptionButtons()
    {
        static void Label(Button button, string label)
        {
            AutomationProperties.SetName(button, label);
            ToolTipService.SetToolTip(button, label);
        }

        var presenter = AppWindow.Presenter as OverlappedPresenter;
        var maximized = presenter?.State == OverlappedPresenterState.Maximized;
        CaptionMinimize.IsEnabled = presenter?.IsMinimizable == true;
        CaptionMaximize.IsEnabled = maximized || presenter?.IsMaximizable == true;
        CaptionMaximizeIcon.Glyph = maximized ? "\uE923" : "\uE922";
        Label(CaptionMinimize, Ui("Minimize"));
        Label(CaptionMaximize, Ui(maximized ? "Restore window" : "Maximize"));
        Label(CaptionClose, Ui("Close"));
    }
}