// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（partial）：标题栏按钮部分，提供自定义窗口标题栏按钮。
//
// Main  window  (partial):  the  caption  buttons  part,  providing  custom 
// window  caption  buttons.
// ============================================================================

using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace CMCLauncher.WinUI;

public sealed partial class MainWindow
{
    void InitializeCaptionButtons()
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter)
            presenter.SetBorderAndTitleBar(true, false);
        SetTitleBar(TitleDragRegion);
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
        AppWindow.Changed += (_, _) => RefreshCaptionButtons();
        RefreshCaptionButtons();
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