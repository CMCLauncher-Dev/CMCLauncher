// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（partial）：窗口客户区框架部分，处理无边框窗口的客户区与框架几何。
//
// Main  window  (partial):  the  window  client  frame  part,  handling  the 
// client  area  and  frame  geometry  of  the  borderless  window.
// ============================================================================

using System.ComponentModel;
using System.Runtime.InteropServices;
using WinRT.Interop;

namespace CMCLauncher.WinUI;

public sealed partial class MainWindow
{
    const uint FrameNcCalcSize = 0x0083;
    const uint FrameNcHitTest = 0x0084;
    const uint FrameNcDestroy = 0x0082;
    const uint FrameNcLeftButtonDown = 0x00A1;
    const uint FrameSystemCommand = 0x0112;
    const nuint FrameSystemMove = 0xF010;
    const int FrameHitCaption = 2;
    const nuint FullClientSubclassId = 0x434D434C;
    FrameSubclassProc? fullClientCallback;
    bool? glassClientFrame;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    delegate nint FrameSubclassProc(
        nint hwnd,
        uint message,
        nuint wParam,
        nint lParam,
        nuint id,
        nuint data
    );

    [DllImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool SetWindowSubclass(
        nint hwnd,
        FrameSubclassProc callback,
        nuint id,
        nuint data
    );

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool RemoveWindowSubclass(nint hwnd, FrameSubclassProc callback, nuint id);

    [DllImport("comctl32.dll")]
    static extern nint DefSubclassProc(nint hwnd, uint message, nuint wParam, nint lParam);

    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")]
    static extern nint FrameDefWindowProc(nint hwnd, uint message, nuint wParam, nint lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool IsZoomed(nint hwnd);

    [DllImport("user32.dll")]
    static extern uint GetDpiForWindow(nint hwnd);

    [DllImport("user32.dll")]
    static extern int GetSystemMetricsForDpi(int index, uint dpi);

    [StructLayout(LayoutKind.Sequential)]
    struct FrameRect
    {
        public int Left,
            Top,
            Right,
            Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FramePoint
    {
        public int X,
            Y;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowRect")]
    static extern bool FrameGetWindowRect(nint hwnd, out FrameRect rect);

    [DllImport("user32.dll", EntryPoint = "GetClientRect")]
    static extern bool FrameGetClientRect(nint hwnd, out FrameRect rect);

    [DllImport("user32.dll", EntryPoint = "ClientToScreen")]
    static extern bool FrameClientToScreen(nint hwnd, ref FramePoint point);

    // Extending the DWM glass frame does not expand the HWND client rectangle. With a
    // transparent backdrop the remaining resize border is visible as a see-through strip.
    // Fill the whole normal window while retaining the existing backdrop and its opacity.
    void InitializeFullClientFrame()
    {
        var hwnd = WindowNative.GetWindowHandle(this);
        fullClientCallback = FullClientWindowProc;
        if (!SetWindowSubclass(hwnd, fullClientCallback, FullClientSubclassId, 0))
            throw new Win32Exception(
                Marshal.GetLastPInvokeError(),
                "Cannot initialize the window client frame."
            );
        Closed += (_, _) =>
        {
            if (fullClientCallback != null)
                RemoveWindowSubclass(hwnd, fullClientCallback, FullClientSubclassId);
        };
        UpdateClientFrame(store.Config.Settings.MicaEffect);
        InitializeTaskbarPreview();
    }

    void UpdateClientFrame(bool glass, bool refresh = false)
    {
        if (fullClientCallback == null || (!refresh && glassClientFrame == glass))
            return;
        glassClientFrame = glass;
        var hwnd = WindowNative.GetWindowHandle(this);
        var style = GetWindowLong(hwnd, GWL_EXSTYLE);
        if ((style & WS_EX_LAYERED) == 0)
            SetWindowLong(hwnd, GWL_EXSTYLE, style | WS_EX_LAYERED);
        var margins = new MARGINS
        {
            cxLeftWidth = -1,
            cxRightWidth = -1,
            cyTopHeight = -1,
            cyBottomHeight = -1,
        };
        DwmExtendFrameIntoClientArea(hwnd, ref margins);
        SetWindowPos(
            hwnd,
            0,
            0,
            0,
            0,
            0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_FRAMECHANGED | 0x0010
        );
    }

    nint FullClientWindowProc(
        nint hwnd,
        uint message,
        nuint wParam,
        nint lParam,
        nuint id,
        nuint data
    )
    {
        if (message is RequestTaskbarThumbnail or RequestTaskbarPeek &&
            SupplyTaskbarPreview(hwnd, message, lParam))
            return 0;

        // Always keep the managed delegate alive for the complete native callback lifetime.
        if (message == FrameNcDestroy)
        {
            if (fullClientCallback != null)
                RemoveWindowSubclass(hwnd, fullClientCallback, id);
            return DefSubclassProc(hwnd, message, wParam, lParam);
        }
        if (message == FrameNcCalcSize && wParam != 0 && lParam != 0 && !IsZoomed(hwnd))
        {
            // NCCALCSIZE_PARAMS starts with the proposed window RECT. Let WinUI process
            // the message first, then retain that complete rectangle as the client area.
            var proposed = Marshal.PtrToStructure<FrameRect>(lParam);
            DefSubclassProc(hwnd, message, wParam, lParam);
            Marshal.StructureToPtr(proposed, lParam, false);
            return 0;
        }
        // WinUI handles its own drag region. A caption hit supplied by this subclass
        // also needs default Win32 processing to start the native move loop.
        if (
            (message == FrameNcLeftButtonDown && wParam == FrameHitCaption)
            || (message == FrameSystemCommand && (wParam & 0xFFF0) == FrameSystemMove)
        )
            return FrameDefWindowProc(hwnd, message, wParam, lParam);

        var result = DefSubclassProc(hwnd, message, wParam, lParam);
        if (message != FrameNcHitTest)
            return result;

        var dpi = GetDpiForWindow(hwnd);
        var position = lParam.ToInt64();
        var x = unchecked((short)position);
        var y = unchecked((short)(position >> 16));
        if (
            !IsZoomed(hwnd)
            && (GetWindowLong(hwnd, -16) & 0x00040000) != 0
            && FrameGetWindowRect(hwnd, out var rect)
        )
        {
            var horizontal = GetSystemMetricsForDpi(32, dpi) + GetSystemMetricsForDpi(92, dpi);
            var vertical = GetSystemMetricsForDpi(33, dpi) + GetSystemMetricsForDpi(92, dpi);
            var captionWidth = Math.Max(138, CaptionButtonInset.ActualWidth) * dpi / 96.0;
            if (
                x >= rect.Right - captionWidth && x < rect.Right
                && y >= rect.Top + 1 && y < rect.Top + CaptionButtonInset.Height * dpi / 96.0
            )
                return 1;
            var hit = FrameResizeHit(
                rect,
                x,
                y,
                horizontal,
                vertical
            );
            if (hit != 0 && (result == 1 || result == FrameHitCaption))
                return hit;
        }

        // The drag region starts at the client origin. Resolve its native hit test
        // independently of the translucent XAML background and keep buttons in the client area.
        var origin = new FramePoint();
        if (FrameClientToScreen(hwnd, ref origin))
        {
            var clientX = x - origin.X;
            var clientY = y - origin.Y;
            var titleWidth = CustomTitleBar.ActualWidth * dpi / 96.0;
            var titleHeight = CustomTitleBar.ActualHeight * dpi / 96.0;
            var dragWidth = TitleDragRegion.ActualWidth * dpi / 96.0;
            var maximized = IsZoomed(hwnd);
            if (
                clientX >= 0 && clientX < titleWidth
                && clientY >= 0 && clientY < titleHeight
            )
            {
                if (clientX >= dragWidth)
                {
                    if (maximized)
                        return 1;
                }
                else if (maximized || result == -1 || result == 0 || result == 1)
                    return FrameHitCaption;
            }
            if (
                maximized
                && FrameGetClientRect(hwnd, out var clientRect)
                && clientX >= 0 && clientX < clientRect.Right
                && clientY >= 0 && clientY < clientRect.Bottom
                && (result == -1 || result == 0)
            )
                return 1;
        }
        return result;
    }

    static int FrameResizeHit(FrameRect rect, int x, int y, int horizontal, int vertical)
    {
        if (x < rect.Left || x >= rect.Right || y < rect.Top || y >= rect.Bottom)
            return 0;
        var left = x < rect.Left + horizontal;
        var right = x >= rect.Right - horizontal;
        var top = y < rect.Top + vertical;
        var bottom = y >= rect.Bottom - vertical;
        return top
            ? left
                ? 13
                : right
                    ? 14
                    : 12
            : bottom
                ? left
                    ? 16
                    : right
                        ? 17
                        : 15
                : left
                    ? 10
                    : right
                        ? 11
                        : 0;
    }
}