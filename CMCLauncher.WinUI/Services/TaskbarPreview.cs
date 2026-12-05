// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// WinUI 主窗口扩展：任务栏缩略图预览。将窗口内容渲染为位图缓存，并通过
// DWM API（DwmSetIconicThumbnail / DwmSetIconicLivePreviewBitmap）为任务栏
// 缩略图与 Peek 预览提供自定义位图，支持透明像素与主题背景合成。
//
// WinUI main window extension: taskbar thumbnail preview. Renders the window
// content into a cached bitmap and supplies custom bitmaps to the taskbar
// thumbnail and Peek preview via DWM APIs (DwmSetIconicThumbnail /
// DwmSetIconicLivePreviewBitmap), with transparent-pixel and themed
// background compositing.
// ============================================================================

using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Security.Cryptography;
using WinRT.Interop;

namespace CMCLauncher.WinUI;

public sealed partial class MainWindow
{
    private const uint RequestTaskbarThumbnail = 0x0323;
    private const uint RequestTaskbarPeek = 0x0326;
    private const int ForceIconicRepresentation = 7;
    private const int HasIconicBitmap = 10;
    private sealed record WindowPreview(int Width, int Height, byte[] Pixels);
    private WindowPreview? taskbarPreview;
    private bool taskbarPreviewEnabled;
    private bool taskbarCapturePending;
    private bool taskbarPreviewClosed;

    [StructLayout(LayoutKind.Sequential)]
    private struct DibHeader
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, BitCount;
        public uint Compression, SizeImage;
        public int XPixelsPerMeter, YPixelsPerMeter;
        public uint ColorsUsed, ColorsImportant;
    }

    [DllImport("gdi32.dll")]
    private static extern nint CreateDIBSection(nint dc, ref DibHeader header, uint usage, out nint bits, nint section, uint offset);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint handle);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetIconicThumbnail(nint hwnd, nint bitmap, uint flags);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetIconicLivePreviewBitmap(nint hwnd, nint bitmap, nint clientOffset, uint flags);

    [DllImport("dwmapi.dll")]
    private static extern int DwmInvalidateIconicBitmaps(nint hwnd);

    private void InitializeTaskbarPreview()
    {
        if (Verifying || Content is not FrameworkElement root)
            return;
        root.Loaded += OnTaskbarPreviewLoaded;
        Activated += OnTaskbarPreviewActivated;
        Closed += (_, _) =>
        {
            taskbarPreviewClosed = true;
            root.Loaded -= OnTaskbarPreviewLoaded;
            Activated -= OnTaskbarPreviewActivated;
            taskbarPreviewEnabled = false;
            taskbarPreview = null;
        };
    }

    private void OnTaskbarPreviewLoaded(object sender, RoutedEventArgs args) => QueueTaskbarPreview();

    private void OnTaskbarPreviewActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState != WindowActivationState.Deactivated)
            QueueTaskbarPreview();
    }

    private void QueueTaskbarPreview()
    {
        if (taskbarPreviewClosed || Verifying || taskbarCapturePending || dialogOpen ||
            Content is not FrameworkElement { IsLoaded: true } root ||
            AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter
                { State: Microsoft.UI.Windowing.OverlappedPresenterState.Minimized })
            return;

        taskbarCapturePending = true;
        if (!DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
            () => _ = CaptureTaskbarPreviewAsync(root)))
            taskbarCapturePending = false;
    }

    private async Task CaptureTaskbarPreviewAsync(FrameworkElement root)
    {
        try
        {
            if (taskbarPreviewClosed || !root.IsLoaded || dialogOpen || root.ActualWidth < 1 || root.ActualHeight < 1)
                return;
            var scale = Math.Min(root.XamlRoot.RasterizationScale, 1920 / Math.Max(root.ActualWidth, root.ActualHeight));
            var bitmap = new RenderTargetBitmap();
            await bitmap.RenderAsync(root, Math.Max(1, (int)(root.ActualWidth * scale)),
                Math.Max(1, (int)(root.ActualHeight * scale)));
            CryptographicBuffer.CopyToByteArray(await bitmap.GetPixelsAsync(), out var pixels);
            if (taskbarPreviewClosed || !root.IsLoaded || bitmap.PixelWidth == 0 || bitmap.PixelHeight == 0 ||
                !Enumerable.Range(0, pixels.Length / 4).Any(index => pixels[index * 4 + 3] != 0))
                return;
            var hwnd = WindowNative.GetWindowHandle(this);
            taskbarPreview = new(bitmap.PixelWidth, bitmap.PixelHeight, pixels);
            if (!taskbarPreviewEnabled)
            {
                var enabled = 1;
                if (DwmSetWindowAttribute(hwnd, HasIconicBitmap, ref enabled, sizeof(int)) < 0 ||
                    DwmSetWindowAttribute(hwnd, ForceIconicRepresentation, ref enabled, sizeof(int)) < 0)
                    return;
                taskbarPreviewEnabled = true;
            }
            _ = DwmInvalidateIconicBitmaps(hwnd);
        }
        catch (Exception error) when (error is COMException or InvalidOperationException or ArgumentException)
        {
            RuntimeLog.Write("DEBUG", "Taskbar preview was unavailable.");
        }
        finally { taskbarCapturePending = false; }
    }

    private bool SupplyTaskbarPreview(nint hwnd, uint message, nint dimensions)
    {
        if (!taskbarPreviewEnabled || taskbarPreview is not { } preview)
            return false;
        var thumbnail = message == RequestTaskbarThumbnail;
        var packed = unchecked((uint)dimensions.ToInt64());
        var maxWidth = thumbnail ? (int)(packed >> 16) : preview.Width;
        var maxHeight = thumbnail ? (int)(packed & 0xffff) : preview.Height;
        if (maxWidth <= 0 || maxHeight <= 0)
            return false;

        var scale = Math.Min(1, Math.Min((double)maxWidth / preview.Width, (double)maxHeight / preview.Height));
        var width = Math.Max(1, (int)(preview.Width * scale));
        var height = Math.Max(1, (int)(preview.Height * scale));
        var header = new DibHeader
        {
            Size = (uint)Marshal.SizeOf<DibHeader>(),
            Width = width,
            Height = -height,
            Planes = 1,
            BitCount = 32,
        };
        var handle = CreateDIBSection(0, ref header, 0, out var bits, 0, 0);
        if (handle == 0)
            return false;
        try
        {
            var pixels = new byte[width * height * 4];
            var background = lightTheme ? 240 : 30;
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var src = (y * preview.Height / height * preview.Width + x * preview.Width / width) * 4;
                var dst = (y * width + x) * 4;
                var backdrop = background * (255 - preview.Pixels[src + 3]) / 255;
                for (var channel = 0; channel < 3; channel++)
                    pixels[dst + channel] = (byte)Math.Min(255, preview.Pixels[src + channel] + backdrop);
                pixels[dst + 3] = 255;
            }
            Marshal.Copy(pixels, 0, bits, pixels.Length);
            return (thumbnail ? DwmSetIconicThumbnail(hwnd, handle, 0) :
                DwmSetIconicLivePreviewBitmap(hwnd, handle, 0, 0)) >= 0;
        }
        finally { _ = DeleteObject(handle); }
    }
}
