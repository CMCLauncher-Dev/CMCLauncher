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

    static int ResizeHitAt(nint hwnd, nint position)
    {
        const int GwlStyle = -16, ThickFrame = 0x00040000;
        if (IsZoomed(hwnd) || (GetWindowLong(hwnd, GwlStyle) & ThickFrame) == 0
            || !FrameGetWindowRect(hwnd, out var rect))
            return 0;
        var dpi = GetDpiForWindow(hwnd);
        var padding = GetSystemMetricsForDpi(92, dpi);
        return FrameResizeHit(rect, unchecked((short)position), unchecked((short)(position >> 16)),
            GetSystemMetricsForDpi(32, dpi) + padding, GetSystemMetricsForDpi(33, dpi) + padding);
    }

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
        InitializeResizeHandles();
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
        if (message == 0x0020 && (lParam & 0xffff) is >= 10 and <= 17) // WM_SETCURSOR
            return FrameDefWindowProc(hwnd, message, wParam, lParam);
        if (message == FrameNcHitTest)
        {
            var resize = ResizeHitAt(hwnd, lParam);
            if (resize != 0)
                return resize;
        }

        // WinUI handles its own drag region. A caption hit supplied by this subclass
        // also needs default Win32 processing to start the native move loop.
        if (
            (message == FrameNcLeftButtonDown && wParam is FrameHitCaption or >= 10 and <= 17)
            || (message == FrameSystemCommand && (wParam & 0xFFF0) is FrameSystemMove or 0xF000)
        )
            return FrameDefWindowProc(hwnd, message, wParam, lParam);

        var result = DefSubclassProc(hwnd, message, wParam, lParam);
        if (message != FrameNcHitTest)
            return result;

        var dpi = GetDpiForWindow(hwnd);
        var position = lParam.ToInt64();
        var x = unchecked((short)position);
        var y = unchecked((short)(position >> 16));
        // The drag region starts at the client origin. Resolve its native hit test
        // independently of the translucent XAML background and keep buttons in the client area.
        var origin = new FramePoint();
        if (FrameClientToScreen(hwnd, ref origin))
        {
            var clientX = x - origin.X;
            var clientY = y - origin.Y;
            if (
                clientX >= 0 && clientX < TitleDragRegion.ActualWidth * dpi / 96.0
                && clientY >= 0 && clientY < TitleDragRegion.ActualHeight * dpi / 96.0
                && (result == -1 || result == 0 || result == 1)
            )
                return FrameHitCaption;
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