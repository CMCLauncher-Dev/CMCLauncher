using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using WinRT.Interop;

namespace CMCLauncher.WinUI;

public sealed partial class MainWindow
{
    readonly List<ResizeHandle> resizeHandles = [];

    void InitializeResizeHandles()
    {
        for (int hit = 10; hit <= 17; hit++)
        {
            var handle = new ResizeHandle(this, hit);
            Grid.SetRowSpan(handle, 2);
            ModpackDropRoot.Children.Add(handle);
            resizeHandles.Add(handle);
        }

        void Refresh()
        {
            var enabled = AppWindow.Presenter is OverlappedPresenter
                { IsResizable: true, State: OverlappedPresenterState.Restored };
            foreach (var handle in resizeHandles)
                handle.IsHitTestVisible = enabled;
        }
        AppWindow.Changed += (_, e) =>
        {
            if (e.DidPresenterChange || e.DidSizeChange)
                Refresh();
        };
        Refresh();
    }

    // XAML can receive client input instead of WM_NCHITTEST on the extended frame.
    sealed class ResizeHandle : Grid
    {
        readonly MainWindow owner;
        public int Hit { get; }
        FrameRect start;
        PointInt32 pointerStart;
        uint? captured;

        public ResizeHandle(MainWindow owner, int hit)
        {
            this.owner = owner;
            Hit = hit;
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            HorizontalAlignment = hit switch
            {
                10 or 13 or 16 => HorizontalAlignment.Left,
                11 or 14 or 17 => HorizontalAlignment.Right,
                _ => HorizontalAlignment.Stretch,
            };
            VerticalAlignment = hit switch
            {
                12 or 13 or 14 => VerticalAlignment.Top,
                15 or 16 or 17 => VerticalAlignment.Bottom,
                _ => VerticalAlignment.Stretch,
            };
            if (hit is not (12 or 15))
                Width = hit is 10 or 11 ? 6 : 12;
            if (hit is not (10 or 11))
                Height = hit is 12 or 15 ? 6 : 12;
            ProtectedCursor = InputSystemCursor.Create(hit switch
            {
                10 or 11 => InputSystemCursorShape.SizeWestEast,
                12 or 15 => InputSystemCursorShape.SizeNorthSouth,
                13 or 17 => InputSystemCursorShape.SizeNorthwestSoutheast,
                _ => InputSystemCursorShape.SizeNortheastSouthwest,
            });
            PointerPressed += Press;
            PointerMoved += MovePointer;
            PointerReleased += (_, e) => ReleasePointerCapture(e.Pointer);
            PointerCaptureLost += (_, e) =>
            {
                if (e.Pointer.PointerId == captured)
                    captured = null;
            };
        }

        PointInt32 ScreenPoint(PointerRoutedEventArgs e)
        {
            var point = e.GetCurrentPoint(owner.ModpackDropRoot).Position;
            var scale = XamlRoot.RasterizationScale;
            var origin = owner.AppWindow.Position;
            return new(origin.X + (int)Math.Round(point.X * scale), origin.Y + (int)Math.Round(point.Y * scale));
        }

        void Press(object sender, PointerRoutedEventArgs e)
        {
            if (captured != null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed
                || !FrameGetWindowRect(WindowNative.GetWindowHandle(owner), out start)
                || !CapturePointer(e.Pointer))
                return;
            captured = e.Pointer.PointerId;
            pointerStart = ScreenPoint(e);
            e.Handled = true;
        }

        void MovePointer(object sender, PointerRoutedEventArgs e)
        {
            if (captured != e.Pointer.PointerId)
                return;
            var point = ScreenPoint(e);
            Resize(start, point.X - pointerStart.X, point.Y - pointerStart.Y);
            e.Handled = true;
        }

        public void Resize(FrameRect rect, int dx, int dy)
        {
            var minWidth = Math.Min(800, rect.Right - rect.Left);
            var minHeight = Math.Min(500, rect.Bottom - rect.Top);
            if (Hit is 10 or 13 or 16)
                rect.Left = Math.Min(rect.Left + dx, rect.Right - minWidth);
            if (Hit is 11 or 14 or 17)
                rect.Right = Math.Max(rect.Right + dx, rect.Left + minWidth);
            if (Hit is 12 or 13 or 14)
                rect.Top = Math.Min(rect.Top + dy, rect.Bottom - minHeight);
            if (Hit is 15 or 16 or 17)
                rect.Bottom = Math.Max(rect.Bottom + dy, rect.Top + minHeight);
            owner.AppWindow.MoveAndResize(new RectInt32(rect.Left, rect.Top,
                rect.Right - rect.Left, rect.Bottom - rect.Top));
        }
    }
}
