// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 桌面动效：提供界面过渡与动效相关的辅助逻辑。
//
// Desktop  motion:  provides  helper  logic  for  UI  transitions  and 
// animations.
// ============================================================================

// ============================================================================
// 桌面端动效时长常量：页面切换、导航、提示与内存分配动画。
//
// Desktop motion duration constants: page transitions, navigation, toasts,
// and memory-allocation animations.
// ============================================================================

namespace CMCLauncher;

// 桌面端动效时长常量（单位：毫秒），供各 UI 框架共享。
// Desktop motion duration constants (in milliseconds), shared by all UI frameworks.
public static class DesktopMotion
{
    // 页面交叉淡入淡出时长。
    // Page cross-fade duration.
    public const int PageCrossFade = 320;

    // 导航指示器动画时长。
    // Navigation indicator animation duration.
    public const int NavigationIndicator = 180;

    // 导航子菜单动画时长。
    // Navigation submenu animation duration.
    public const int NavigationSubmenu = 210;

    // 提示（Toast）进入动画时长。
    // Toast enter animation duration.
    public const int ToastEnter = 240;

    // 提示（Toast）退出动画时长。
    // Toast exit animation duration.
    public const int ToastExit = 650;

    // 内存分配动画时长。
    // Memory allocation animation duration.
    public const int MemoryAllocation = 450;

    // WinUI 时长缩放因子（WinUI 动画比 Avalonia 快，按此比例缩短）。
    // WinUI duration scaling factor (WinUI animations run faster and are
    // shortened by this ratio).
    public const double WinUiDurationFactor = .5;
}