// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// MainWindow  的部分类：窗口框架（Window  Frame）验证逻辑。在验证模式下运行，检查  WinUI 
// 无边框窗口的客户区覆盖、原生缩放命中测试、玻璃（Mica/Glass）背景切换以及最大化/还原行为。
//
// Partial  class  of  MainWindow:  Window  Frame  verification  logic.  Runs 
// in  verification  mode,  checking  client  area  coverage,  native  resize 
// hit-testing,  glass  (Mica/Glass)  backdrop  switching,  and 
// maximize/restore  behavior  of  the  WinUI  borderless  window.
// ============================================================================

using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.UI.Xaml.Hosting;
using WinRT.Interop;

namespace CMCLauncher.WinUI;

/// <summary>
/// MainWindow 的部分类：窗口框架（Window Frame）验证逻辑。
/// 在验证模式下运行，检查 WinUI 无边框窗口的客户区覆盖、
/// 原生缩放命中测试、玻璃（Mica/Glass）背景切换以及最大化/还原行为。
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>
    /// P/Invoke：user32.dll 的 SendMessageW，用于向窗口句柄发送
    /// WM_NCHITTEST 等消息，以验证原生缩放命中区域。
    /// </summary>
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    static extern nint FrameSendMessage(nint hwnd, uint message, nuint wParam, nint lParam);

    /// <summary>
    /// 捕获当前窗口的框架几何信息（窗口/客户区尺寸、边距、根元素尺寸、
    /// 光栅化缩放、合成器视觉尺寸），并序列化为 JSON 写入
    /// <directory>/window-frame.json，供验证流程比对。
    /// </summary>
    async Task CaptureFrameGeometry(string directory)
    {
        var hwnd = WindowNative.GetWindowHandle(this);
        FrameGetWindowRect(hwnd, out var window);
        FrameGetClientRect(hwnd, out var client);
        var origin = new FramePoint();
        FrameClientToScreen(hwnd, ref origin);
        var visual = ElementCompositionPreview.GetElementVisual(ModpackDropRoot);
        var scale = ModpackDropRoot.XamlRoot?.RasterizationScale ?? 1;
        // 汇总窗口框架的关键几何数据
        var data = new
        {
            WindowWidth = window.Right - window.Left,
            WindowHeight = window.Bottom - window.Top,
            ClientWidth = client.Right - client.Left,
            ClientHeight = client.Bottom - client.Top,
            ClientLeftInset = origin.X - window.Left,
            ClientTopInset = origin.Y - window.Top,
            RootWidth = ModpackDropRoot.ActualWidth,
            RootHeight = ModpackDropRoot.ActualHeight,
            Scale = scale,
            VisualWidth = visual.Size.X,
            VisualHeight = visual.Size.Y,
        };
        await File.WriteAllTextAsync(
            Path.Combine(directory, "window-frame.json"),
            JsonSerializer.Serialize(data)
        );
    }

    /// <summary>
    /// 验证窗口客户区与原生框架的一致性：
    /// 1. 客户区必须完整覆盖原生窗口（无透明缩放条）；
    /// 2. 四条边的 WM_NCHITTEST 命中测试返回正确的缩放区域代码；
    /// 3. 四个角的命中测试返回正确的角缩放分类；
    /// 4. 切换玻璃（Mica）背景时合成器保持稳定，且不破坏自定义标题栏按钮；
    /// 5. 最大化/最小化/还原时正确持久化启动模式，且不覆盖正常尺寸。
    /// </summary>
    async Task VerifyWindowClientFrame(Action<bool, string> check, string directory)
    {
        var hwnd = WindowNative.GetWindowHandle(this);
        FrameGetWindowRect(hwnd, out var window);
        FrameGetClientRect(hwnd, out var client);
        var origin = new FramePoint();
        FrameClientToScreen(hwnd, ref origin);
        // 客户区应完整覆盖原生窗口：无透明缩放条
        check(
            client.Right == window.Right - window.Left
                && client.Bottom == window.Bottom - window.Top
                && origin.X == window.Left
                && origin.Y == window.Top,
            "normal window client area covers the complete native window without transparent resize strips"
        );
        var centerX = window.Left + (window.Right - window.Left) / 2;
        var centerY = window.Top + (window.Bottom - window.Top) / 2;
        // 四条边的缩放命中测试：左=10、右=11、上=12、下=15
        foreach (
            var (x, y, expected) in new[]
            {
                (window.Left + 1, centerY, 10),
                (window.Right - 2, centerY, 11),
                (centerX, window.Top + 1, 12),
                (centerX, window.Bottom - 2, 15),
            }
        )
        {
            var point = (nint)((long)(ushort)x | ((long)(ushort)y << 16));
            check(
                FrameSendMessage(hwnd, FrameNcHitTest, 0, point) == expected,
                "native window resize hit test " + expected
            );
        }
        // 四个角的缩放分类：左上=13、右上=14、左下=16、右下=17
        foreach (
            var (x, y, expected) in new[]
            {
                (window.Left, window.Top, 13),
                (window.Right - 1, window.Top, 14),
                (window.Left, window.Bottom - 1, 16),
                (window.Right - 1, window.Bottom - 1, 17),
            }
        )
        {
            var point = (nint)((long)(ushort)x | ((long)(ushort)y << 16));
            check(
                FrameResizeHit(window, x, y, 11, 11) == expected
                    && FrameSendMessage(hwnd, FrameNcHitTest, 0, point) == expected,
                "corner resize classification " + expected
            );
        }
        var childHandles = new List<nint>();
        EnumChildWindows(
            hwnd,
            (child, _) =>
            {
                childHandles.Add(child);
                return true;
            },
            0
        );
        foreach (
            var (x, y, expected) in new[]
            {
                (window.Left + 1, centerY, 10),
                (window.Right - 2, centerY, 11),
                (centerX, window.Top + 1, 12),
                (centerX, window.Bottom - 2, 15),
                (window.Left, window.Top, 13),
                (window.Right - 1, window.Top, 14),
                (window.Left, window.Bottom - 1, 16),
                (window.Right - 1, window.Bottom - 1, 17),
            }
        )
        {
            var point = (nint)((long)(ushort)x | ((long)(ushort)y << 16));
            foreach (var child in childHandles)
                if (
                    FrameGetWindowRect(child, out var childRect)
                    && x >= childRect.Left && x < childRect.Right
                    && y >= childRect.Top && y < childRect.Bottom
                )
                    check(
                        FrameSendMessage(child, FrameNcHitTest, 0, point) == FrameHitTransparent,
                        "child window passes resize border hit test " + expected
                    );
        }
        // 保存当前玻璃/模糊设置，验证结束后恢复
        var settings = store.Config.Settings;
        var savedGlass = settings.MicaEffect;
        var savedBlur = settings.GlassBackgroundBlur;
        var savedOpacity = settings.GlassOpacityPercent;
        var savedBackground = settings.CustomBackground;
        try
        {
            settings.GlassOpacityPercent = 0;
            object? stableBackdrop = null;
            // 反复切换玻璃背景，验证合成器路径稳定
            foreach (var (glass, customBackground) in new[]
            {
                (false, false), (true, false), (false, true), (true, true), (false, false)
            })
            {
                settings.MicaEffect = glass;
                settings.CustomBackground = customBackground
                    ? Path.Combine(AppContext.BaseDirectory, "assets", "cmc-logo.png")
                    : "";
                // 背景模糊由系统材质接管后会改变合成器路径，验证窗口骨架时
                // 保持纯透明路径，确保该断言覆盖 compositor 本身的稳定性。
                settings.GlassBackgroundBlur = false;
                var verifying = Verifying;
                try
                {
                    Verifying = false;
                    ApplyBackdrop(glass);
                    ApplyTheme();
                }
                finally
                {
                    Verifying = verifying;
                }
                // 切换玻璃时合成器保持稳定：背景始终为透明、窗口保持分层、
                // SystemBackdrop 实例不变、glassClientFrame 与当前玻璃状态一致
                check(
                    SystemBackdrop is TransparentBackdrop
                        && (GetWindowLong(hwnd, GWL_EXSTYLE) & WS_EX_LAYERED) != 0
                        && (stableBackdrop == null || ReferenceEquals(stableBackdrop, SystemBackdrop))
                        && glassClientFrame == glass,
                    "switching glass preserves the window's compositor: " + glass
                );
                stableBackdrop = SystemBackdrop;
                // 玻璃开启时：不透明度映射到可见内容背景，且保留自定义标题栏按钮
                if (glass)
                    check(
                        WindowBackground.Color.A == (byte)Math.Round(
                            Math.Clamp(store.Config.Settings.GlassOpacityPercent, 0, 100) * 255 / 100.0
                        )
                            && Sidebar.Parent is Microsoft.UI.Xaml.Controls.Panel contentGrid
                            && ReferenceEquals(contentGrid.Background, WindowBackground)
                            && CaptionClose.Visibility == Microsoft.UI.Xaml.Visibility.Visible,
                        "glass maps its opacity onto the visible content background and retains custom caption buttons: " + store.Config.Settings.GlassOpacityPercent
                    );
                // 自定义标题栏按钮布局：32-DIP 高度，对齐顶部和右边缘
                CustomTitleBar.UpdateLayout();
                var titleY = window.Top + (int)Math.Round(24 * GetDpiForWindow(hwnd) / 96.0);
                var titlePoint = (nint)((long)(ushort)centerX | ((long)(ushort)titleY << 16));
                check(
                    (backgroundBrush.ImageSource != null) == customBackground
                        && FrameSendMessage(hwnd, FrameNcHitTest, 0, titlePoint) == FrameHitCaption,
                    $"the title bar receives native drag input with glass={glass}, custom background={customBackground}"
                );
                var closeEdge = CaptionClose.TransformToVisual(CustomTitleBar).TransformPoint(
                    new Windows.Foundation.Point(CaptionClose.ActualWidth, 0)
                );
                check(
                    CaptionClose.ActualWidth > 0
                        && CaptionClose.ActualHeight == 32
                        && CaptionMinimize.ActualHeight == CaptionClose.ActualHeight
                        && CaptionMaximize.ActualHeight == CaptionClose.ActualHeight
                        && Math.Abs(closeEdge.Y) < 0.5
                        && Math.Abs(closeEdge.X - CustomTitleBar.ActualWidth) < 0.5,
                    "32-DIP caption buttons align with the top and right edges with glass option " + glass
                );
                // 关闭按钮在窗口右边缘应接收指针输入（命中测试返回 1）
                check(
                    FrameSendMessage(hwnd, FrameNcHitTest, 0, (nint)(
                        (long)(ushort)(window.Right - 2) | ((long)(ushort)(window.Top + 16) << 16)
                    )) == 1,
                    "the close button receives pointer input at the window's right edge"
                );
            }
            // 验证最大化/最小化/还原的持久化行为
            if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
            {
                var normalWidth = settings.WindowWidth;
                var normalHeight = settings.WindowHeight;
                // 最大化：持久化启动模式，且不覆盖正常尺寸
                presenter.Maximize();
                await Task.Delay(120);
                await store.Save();
                check(new Store(store.Root).Config.Settings.StartMaximized, "maximizing persists startup mode to disk");
                check(settings.WindowWidth == normalWidth && settings.WindowHeight == normalHeight, "maximized geometry does not replace the last normal dimensions");
                // 最小化：保留最后最大化模式
                presenter.Minimize(); await Task.Delay(80);
                CaptureWindowPlacement(); await store.Save();
                check(new Store(store.Root).Config.Settings.StartMaximized, "minimizing preserves the last maximized mode");
                // 重新最大化后，新开窗口应恢复保存的最大化状态
                presenter.Maximize(); await Task.Delay(80);
                var reopened = new MainWindow(new[] { "--verify-datapack-ui", directory });
                var reopenedClosed = new TaskCompletionSource();
                reopened.Closed += (_, _) => reopenedClosed.TrySetResult();
                reopened.Activate(); await Task.Delay(100);
                check(reopened.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter { State: Microsoft.UI.Windowing.OverlappedPresenterState.Maximized },
                    "a fresh window reloads and restores the saved maximized state");
                check(reopened.store.Config.Settings.WindowWidth == normalWidth && reopened.store.Config.Settings.WindowHeight == normalHeight,
                    "maximizing does not overwrite normal restore dimensions");
                reopened.Close(); await reopenedClosed.Task.WaitAsync(TimeSpan.FromSeconds(5));
                // 最大化客户区应尊重显示器工作区，且无圆角裁切
                FrameGetClientRect(hwnd, out var maximized);
                var work = Microsoft
                    .UI.Windowing.DisplayArea.GetFromWindowId(
                        AppWindow.Id,
                        Microsoft.UI.Windowing.DisplayAreaFallback.Nearest
                    )
                    .WorkArea;
                check(
                    maximized.Right <= work.Width && maximized.Bottom <= work.Height,
                    "maximized client area respects monitor work area"
                );
                check(
                    ElementCompositionPreview.GetElementVisual(ModpackDropRoot).Clip == null,
                    "maximized window has no rounded corner cutouts"
                );
                // 还原到正常窗口：持久化窗口化启动模式
                presenter.Restore();
                AppWindow.MoveAndResize(
                    new Windows.Graphics.RectInt32(
                        window.Left,
                        window.Top,
                        window.Right - window.Left,
                        window.Bottom - window.Top
                    )
                );
                await Task.Delay(120);
                await store.Save();
                check(!new Store(store.Root).Config.Settings.StartMaximized, "restoring to normal persists windowed startup mode");
                // 显式启动偏好应在无窗口状态切换的情况下保留
                settings.StartMaximized = true;
                CaptureWindowPlacement(); await store.Save();
                check(new Store(store.Root).Config.Settings.StartMaximized, "an explicit startup preference survives capture without a window state transition");
                settings.StartMaximized = false; await store.Save();
                // 还原后客户区应保持完整覆盖
                FrameGetWindowRect(hwnd, out var restored);
                FrameGetClientRect(hwnd, out var restoredClient);
                check(
                    restoredClient.Right == restored.Right - restored.Left
                        && restoredClient.Bottom == restored.Bottom - restored.Top,
                    "restoring the window keeps full client coverage"
                );
            }
        }
        finally
        {
            // 恢复验证前的玻璃/模糊设置
            settings.GlassBackgroundBlur = savedBlur;
            settings.MicaEffect = savedGlass;
            settings.GlassOpacityPercent = savedOpacity;
            settings.CustomBackground = savedBackground;
            var verifying = Verifying;
            try
            {
                Verifying = false;
                ApplyBackdrop(savedGlass);
                ApplyTheme();
            }
            finally
            {
                Verifying = verifying;
            }
        }
        await CaptureFrameGeometry(directory);
    }
}