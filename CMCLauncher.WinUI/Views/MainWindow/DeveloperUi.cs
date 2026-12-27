// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 遍历可视树，记录控件层级和布局，将可绘制图层导出为矢量图或位图。
// Walk the visual tree, record layout and hierarchy, and export painted layers as vectors or bitmaps.
// ============================================================================
using System.Runtime.InteropServices.WindowsRuntime;
using System.Xml.Linq;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Ellipse = Microsoft.UI.Xaml.Shapes.Ellipse;
using Rectangle = Microsoft.UI.Xaml.Shapes.Rectangle;
using Shape = Microsoft.UI.Xaml.Shapes.Shape;
using VectorPath = Microsoft.UI.Xaml.Shapes.Path;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI.Core;
using WinRT.Interop;

namespace CMCLauncher.WinUI;

public sealed partial class MainWindow
{
    bool exportingUi;
    CancellationTokenSource? uiBatchCancellation;

    void InitializeUiExport() =>
        ModpackDropRoot.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnUiExportKey), true);

    void DeveloperUiPage()
    {
        Header(UiAssetExport.ToolLabel, "Export editable UI assets");
        var instructions = Text(Ui(UiAssetExport.Instructions));
        instructions.TextWrapping = TextWrapping.Wrap;
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(instructions);
        var button = new Button { Content = Ui("Export current view") };
        button.Click += async (_, _) => await ExportUi();
        panel.Children.Add(button);
        var batch = new Button { Content = Ui(UiAssetBatch.Label), Tag = "export-all-pages" };
        batch.Click += async (_, _) => await ExportAllUiPages();
        panel.Children.Add(batch);
        var hint = Text(Ui(UiAssetBatch.Hint));
        hint.TextWrapping = TextWrapping.Wrap;
        panel.Children.Add(hint);
        PageBody.Children.Add(Card(panel));
    }

    async void OnUiExportKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape && uiBatchCancellation is { } batch)
        {
            e.Handled = true;
            batch.Cancel();
            return;
        }
        if (e.Key != VirtualKey.E || !Down(VirtualKey.Control) || !Down(VirtualKey.Shift)
            || Down(VirtualKey.Menu) || Down(VirtualKey.LeftWindows) || Down(VirtualKey.RightWindows)
            || !store.Config.Settings.DeveloperMode || exportingUi)
            return;
        e.Handled = true;
        await ExportUi();

        static bool Down(VirtualKey key) =>
            (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) != 0;
    }

    async Task ExportUi()
    {
        if (exportingUi || dialogOpen || !store.Config.Settings.DeveloperMode)
            return;

        exportingUi = true;
        try
        {
            var modes = new ComboBox
            {
                ItemsSource = new[] { Ui("Export page"), Ui("Export selected controls"), Ui("Export reference image") },
                SelectedIndex = 0,
            };
            AutomationProperties.SetName(modes, Ui("Export"));
            await WaitForUiExportLayout();
            var inspectedPage = page;
            // 先记录可选控件，用户完成选择后再对照当前可视树检查。
            // Record candidate controls before selection and compare them with the live visual tree afterward.
            var candidates = DescribeUi();
            var controls = new ListBox
            {
                SelectionMode = SelectionMode.Multiple, Height = 235, MinWidth = 320,
                ItemsSource = candidates.Select(x => x.Layer).ToArray(),
            };
            AutomationProperties.SetName(controls, Ui("Export selected controls"));
            var panel = new StackPanel { Spacing = 10, MinWidth = 320 };
            panel.Children.Add(modes);
            var hint = Text(Ui(UiAssetExport.ScopeHint));
            hint.TextWrapping = TextWrapping.Wrap;
            var selection = new StackPanel { Spacing = 10, Visibility = Visibility.Collapsed };
            selection.Children.Add(hint);
            selection.Children.Add(controls);
            panel.Children.Add(selection);
            modes.SelectionChanged += (_, _) =>
                selection.Visibility = modes.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
            var dialog = new ContentDialog
            {
                XamlRoot = ModpackDropRoot.XamlRoot,
                Title = Ui(UiAssetExport.ToolLabel),
                Content = panel,
                PrimaryButtonText = Ui("Export"),
                CloseButtonText = Ui("Cancel"),
                DefaultButton = ContentDialogButton.Primary,
            };
            void UpdateSelection() => dialog.IsPrimaryButtonEnabled =
                modes.SelectedIndex != 1 || controls.SelectedItems.Count > 0;
            modes.SelectionChanged += (_, _) => UpdateSelection();
            controls.SelectionChanged += (_, _) => UpdateSelection();
            dialogOpen = true;
            try
            {
                if (await dialog.ShowAsync() != ContentDialogResult.Primary)
                    return;
            }
            finally
            {
                dialogOpen = false;
            }

            var selected = modes.SelectedIndex == 1
                ? controls.SelectedItems.Cast<UiAssetLayer>().Select(x => x.Id).ToHashSet()
                : null;
            if (FolderPickerNative.PickFolder(this) is not { Length: > 0 } destination)
                return;

            await WaitForUiExportLayout();
            var sources = DescribeUi();
            if (page != inspectedPage || selected != null && !UiAssetExport.SelectionStillExists(candidates, sources, selected))
            {
                ShowToast(Ui("The page changed. Open the export again."), InfoBarSeverity.Warning);
                return;
            }

            var result = await WriteUiExport(destination, sources, selected, modes.SelectedIndex == 2);
            ShowToast($"{Ui("Export completed")} · {result}");
        }
        catch (Exception ex)
        {
            RuntimeLog.Write("ERROR", ex.ToString());
            ShowToast($"{Ui("Export failed")} · {ex.Message}", InfoBarSeverity.Error);
        }
        finally
        {
            exportingUi = false;
        }
    }

    async Task WaitForUiExportLayout()
    {
        for (var attempt = 0; attempt < 25 && pageNavigationAnimation != null; attempt++)
            await Task.Delay(16);
        ModpackDropRoot.UpdateLayout();
    }

    Task<string> WriteUiExport(string destination, IReadOnlyList<UiAssetSource> sources,
        IReadOnlySet<int>? selected, bool referenceOnly, string? exportRoute = null, Action? validate = null)
    {
        var route = page;
        var body = PageBody;
        var width = ModpackDropRoot.ActualWidth;
        var height = ModpackDropRoot.ActualHeight;
        var scale = ModpackDropRoot.XamlRoot.RasterizationScale;
        // 由前端提供布局和渲染回调，共享导出器负责筛选图层和写入文件。
        // The frontend supplies layout and rendering callbacks. The shared exporter filters layers and writes files.
        return UiAssetExport.WriteAsync(destination, exportRoute ?? route, "winui", width, height, scale,
            sources, selected, referenceOnly,
            path => RenderUiBitmap(path, ModpackDropRoot), path => RenderUiBlank(path),
            ["DWM backdrops, system title bars, video surfaces and indirect composition visuals are outside XAML bitmap capture."],
            AeroGlassHighlight.Visibility == Visibility.Visible && AeroGlassHighlight.Opacity > 0
                ? path => RenderUiBlank(path, underlay: true) : null,
            () =>
            {
                validate?.Invoke();
                if (page != route || !ReferenceEquals(body, PageBody) || width != ModpackDropRoot.ActualWidth
                    || height != ModpackDropRoot.ActualHeight || scale != ModpackDropRoot.XamlRoot.RasterizationScale)
                    throw new InvalidOperationException(Ui("The page changed. Open the export again."));
            }, cornerRadius: IsZoomed(WindowNative.GetWindowHandle(this)) ? 0 : 8);
    }

    List<UiAssetSource> DescribeUi()
    {
        var result = new List<UiAssetSource>();
        var viewport = new Rect(0, 0, ModpackDropRoot.ActualWidth, ModpackDropRoot.ActualHeight);
        foreach (var child in UiChildren(ModpackDropRoot))
            Visit(child, null, 0, viewport);
        return result;

        void Visit(FrameworkElement element, int? parent, int depth, Rect visible)
        {
            if (element.Visibility != Visibility.Visible || element.Opacity <= 0 || element == VideoWallpaper
                || element == TitleBrandBackground || element == OutgoingPageViewport)
                return;

            var width = element.ActualWidth;
            var height = element.ActualHeight;
            var matrix = element.TransformToVisual(ModpackDropRoot);
            var origin = matrix.TransformPoint(new Point());
            var x = matrix.TransformPoint(new Point(1, 0));
            var y = matrix.TransformPoint(new Point(0, 1));
            var transform = new UiAssetTransform(x.X - origin.X, x.Y - origin.Y, y.X - origin.X, y.Y - origin.Y, origin.X, origin.Y);
            var bounds = UiAssetExport.Bounds(transform, width, height);
            var clip = element.Clip is RectangleGeometry rectangle ? rectangle.Rect
                : element is ScrollViewer ? new Rect(0, 0, width, height) : (Rect?)null;
            if (clip is Rect localClip)
                visible.Intersect(matrix.TransformBounds(localClip));
            if (visible.Width <= 0 || visible.Height <= 0)
                return;

            var children = UiChildren(element);
            var paintBounds = new Rect(bounds.X, bounds.Y, bounds.Width, bounds.Height);
            paintBounds.Intersect(visible);
            var hasPaint = element != TaskDrawerContent && element != CustomTitleBar
                && width > 0 && height > 0 && paintBounds.Width > 0 && paintBounds.Height > 0
                && HasUiPaint(element, children.Length == 0);
            if (!hasPaint && children.Length == 0)
                return;
            var vector = hasPaint ? WinUiVector(element) : null;
            var name = AutomationProperties.GetName(element);
            if (string.IsNullOrWhiteSpace(name))
                name = !string.IsNullOrWhiteSpace(element.Name) ? element.Name : element.Tag as string ?? element.GetType().Name;
            var id = result.Count + 1;
            result.Add(new(new UiAssetLayer(id, parent, name, element.GetType().Name, depth, Canvas.GetZIndex(element),
                bounds, width, height, transform, element.Opacity,
                clip is Rect c ? new(c.X, c.Y, c.Width, c.Height) : null, null, element.Shadow?.GetType().Name,
                (element as TextBlock)?.Text), vector,
                hasPaint && vector == null ? path => RenderUiBitmap(path, element, children, isolate: true) : null, element));
            foreach (var child in children)
                Visit(child, id, depth + 1, visible);
        }
    }

    static bool HasUiPaint(FrameworkElement element, bool leaf) => element switch
    {
        Border border => VisibleBrush(border.Background) || VisibleBrush(border.BorderBrush) && border.BorderThickness != default,
        ContentPresenter presenter => VisibleBrush(presenter.Background)
            || VisibleBrush(presenter.BorderBrush) && presenter.BorderThickness != default,
        Panel panel => VisibleBrush(panel.Background),
        TextBlock text => !string.IsNullOrEmpty(text.Text) && VisibleBrush(text.Foreground),
        Image image => image.Source != null,
        _ => leaf && element.GetType() != typeof(FrameworkElement) && element is not Control,
    };

    static bool VisibleBrush(Brush? brush) => brush is { Opacity: > 0 } && brush is not SolidColorBrush { Color.A: 0 };

    static FrameworkElement[] UiChildren(DependencyObject element) =>
        Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(element))
            .Select(i => VisualTreeHelper.GetChild(element, i)).OfType<FrameworkElement>()
            .OrderBy(Canvas.GetZIndex).ToArray();

    static XElement? WinUiVector(FrameworkElement element)
    {
        if (element.Shadow != null)
            return null;
        switch (element)
        {
            case Border border:
                return Surface(border.Background, border.BorderBrush, border.BorderThickness, border.CornerRadius, border.BackgroundSizing);
            case ContentPresenter content:
                return Surface(content.Background, content.BorderBrush, content.BorderThickness, content.CornerRadius, content.BackgroundSizing);
            case Panel panel:
                return Surface(panel.Background, null, default, default, default);
            case Shape shape when shape is Rectangle or Ellipse && shape.Stretch == Stretch.Fill
                && shape.StrokeStartLineCap == PenLineCap.Flat && shape.StrokeEndLineCap == PenLineCap.Flat
                && shape.StrokeDashCap != PenLineCap.Triangle:
                if (!TryPaint(shape.Fill, "fill", out var shapeFill) || !TryPaint(shape.Stroke, "stroke", out var stroke))
                    return null;
                var inset = stroke == null ? 0 : shape.StrokeThickness / 2;
                var w = Math.Max(0, shape.ActualWidth - 2 * inset);
                var h = Math.Max(0, shape.ActualHeight - 2 * inset);
                var drawing = shape is Rectangle rect
                    ? new XElement("rect", new XAttribute("x", UiAssetExport.Number(inset)), new XAttribute("y", UiAssetExport.Number(inset)),
                        new XAttribute("width", UiAssetExport.Number(w)), new XAttribute("height", UiAssetExport.Number(h)),
                        new XAttribute("rx", UiAssetExport.Number(rect.RadiusX)), new XAttribute("ry", UiAssetExport.Number(rect.RadiusY)))
                    : new XElement("ellipse", new XAttribute("cx", UiAssetExport.Number(shape.ActualWidth / 2)),
                        new XAttribute("cy", UiAssetExport.Number(shape.ActualHeight / 2)),
                        new XAttribute("rx", UiAssetExport.Number(w / 2)), new XAttribute("ry", UiAssetExport.Number(h / 2)));
                UiAssetExport.Shape(drawing, shapeFill?.Value, stroke?.Value, shape.StrokeThickness,
                    shape.StrokeDashCap.ToString(), shape.StrokeLineJoin.ToString(), shape.StrokeDashArray, shape.StrokeDashOffset);
                drawing.SetAttributeValue("stroke-miterlimit", UiAssetExport.Number(shape.StrokeMiterLimit));
                return UiAssetExport.WithPaint(drawing, shapeFill, stroke);
            case VectorPath path when path.Stretch == Stretch.None && path.Data is PathGeometry pathGeometry
                && pathGeometry.Transform == null
                && path.StrokeStartLineCap == PenLineCap.Flat && path.StrokeEndLineCap == PenLineCap.Flat
                && path.StrokeDashCap != PenLineCap.Triangle && SvgPath(pathGeometry) is { } data:
                if (!TryPaint(path.Fill, "fill", out var pathFill) || !TryPaint(path.Stroke, "stroke", out var pathStroke))
                    return null;
                var pathElement = new XElement("path", new XAttribute("d", data),
                    new XAttribute("fill-rule", pathGeometry.FillRule == FillRule.EvenOdd ? "evenodd" : "nonzero"));
                UiAssetExport.Shape(pathElement, pathFill?.Value, pathStroke?.Value, path.StrokeThickness,
                    path.StrokeDashCap.ToString(), path.StrokeLineJoin.ToString(), path.StrokeDashArray, path.StrokeDashOffset);
                pathElement.SetAttributeValue("stroke-miterlimit", UiAssetExport.Number(path.StrokeMiterLimit));
                return UiAssetExport.WithPaint(pathElement, pathFill, pathStroke);
            case TextBlock text when text.Text is { Length: > 0 } value
                && text.Inlines.Count <= 1 && !text.IsTextTrimmed && text.TextAlignment is TextAlignment.Left or TextAlignment.DetectFromContent
                && (text.TextWrapping == TextWrapping.NoWrap || text.LineHeight == 0
                    && text.ActualHeight - text.Padding.Top - text.Padding.Bottom < text.FontSize * 1.8)
                && text.FlowDirection == FlowDirection.LeftToRight && text.CharacterSpacing == 0
                && text.FontStretch == Windows.UI.Text.FontStretch.Normal && text.TextDecorations == Windows.UI.Text.TextDecorations.None
                && double.IsFinite(text.BaselineOffset) && !value.Contains('\n') && !value.Contains('\r')
                && !text.FontFamily.Source.Contains("Icon", StringComparison.OrdinalIgnoreCase)
                && !value.Any(c => char.IsSurrogate(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.PrivateUse)
                && Paint(text.Foreground) is { } fill:
                return UiAssetExport.Text(value, text.Padding.Left, text.BaselineOffset,
                    text.FontFamily.Source, text.FontSize, text.FontWeight.Weight,
                    text.FontStyle != Windows.UI.Text.FontStyle.Normal, fill);
            default:
                return null;
        }

        XElement? Surface(Brush? background, Brush? border, Thickness t, CornerRadius radius, BackgroundSizing sizing)
        {
            if (radius.TopLeft != radius.TopRight || radius.TopLeft != radius.BottomLeft || radius.TopLeft != radius.BottomRight
                || radius.TopLeft > 0 && (t.Left != t.Top || t.Left != t.Right || t.Left != t.Bottom)
                || !TryPaint(background, "background", out var fill) || !TryPaint(border, "border", out var stroke))
                return null;
            var surface = UiAssetExport.Surface(element.ActualWidth, element.ActualHeight, fill?.Value, stroke?.Value,
                t.Left, t.Top, t.Right, t.Bottom, radius.TopLeft, sizing == BackgroundSizing.InnerBorderEdge ? 1 : 0);
            return surface == null ? null : UiAssetExport.WithPaint(surface, fill, stroke);
        }
    }

    static string? SvgPath(PathGeometry geometry)
    {
        var data = new System.Text.StringBuilder();
        foreach (var figure in geometry.Figures)
        {
            if (!figure.IsFilled)
                return null;
            data.Append("M ").Append(Coordinates(figure.StartPoint)).Append(' ');
            foreach (var segment in figure.Segments)
            {
                var command = segment switch
                {
                    LineSegment line => "L " + Coordinates(line.Point),
                    BezierSegment curve => $"C {Coordinates(curve.Point1)} {Coordinates(curve.Point2)} {Coordinates(curve.Point3)}",
                    QuadraticBezierSegment curve => $"Q {Coordinates(curve.Point1)} {Coordinates(curve.Point2)}",
                    ArcSegment arc => $"A {UiAssetExport.Number(arc.Size.Width)} {UiAssetExport.Number(arc.Size.Height)} "
                        + $"{UiAssetExport.Number(arc.RotationAngle)} {(arc.IsLargeArc ? 1 : 0)} "
                        + $"{(arc.SweepDirection == SweepDirection.Clockwise ? 1 : 0)} {Coordinates(arc.Point)}",
                    PolyLineSegment lines => "L " + string.Join(" ", lines.Points.Select(Coordinates)),
                    PolyBezierSegment curves => "C " + string.Join(" ", curves.Points.Select(Coordinates)),
                    PolyQuadraticBezierSegment curves => "Q " + string.Join(" ", curves.Points.Select(Coordinates)),
                    _ => null,
                };
                if (command == null)
                    return null;
                data.Append(command).Append(' ');
            }
            if (figure.IsClosed)
                data.Append("Z ");
        }
        return data.Length == 0 ? null : data.ToString();

        static string Coordinates(Point point) => $"{UiAssetExport.Number(point.X)} {UiAssetExport.Number(point.Y)}";
    }

    static bool TryPaint(Brush? brush, string id, out UiAssetPaint? paint)
    {
        paint = null;
        if (brush == null)
            return true;
        if (brush is SolidColorBrush)
        {
            if (Paint(brush) is { } color)
                paint = new(color);
            return true;
        }
        if (brush is not LinearGradientBrush gradient || gradient.Transform != null || gradient.RelativeTransform != null
            || gradient.ColorInterpolationMode != ColorInterpolationMode.SRgbLinearInterpolation)
            return false;
        paint = UiAssetExport.LinearGradient(id, gradient.StartPoint.X, gradient.StartPoint.Y, gradient.EndPoint.X, gradient.EndPoint.Y,
            gradient.MappingMode == BrushMappingMode.RelativeToBoundingBox, gradient.SpreadMethod.ToString(),
            gradient.GradientStops.Select(x => (x.Offset, x.Color.A, x.Color.R, x.Color.G, x.Color.B)), gradient.Opacity);
        return true;
    }

    static string? Paint(Brush? brush) => brush is SolidColorBrush solid
        ? UiAssetExport.Color(solid.Color.A, solid.Color.R, solid.Color.G, solid.Color.B, solid.Opacity) : null;

    Task RenderUiBlank(string path, bool underlay = false)
    {
        var keep = new HashSet<DependencyObject> { ModpackDropRoot, CustomTitleBar, TaskDrawerContent };
        foreach (var element in keep.ToArray())
            for (var parent = VisualTreeHelper.GetParent(element); parent != null; parent = VisualTreeHelper.GetParent(parent))
                keep.Add(parent);

        var hide = new List<FrameworkElement>();
        FindForeground(ModpackDropRoot);
        return RenderUiBitmap(path, ModpackDropRoot, hide);

        void FindForeground(FrameworkElement element)
        {
            foreach (var child in UiChildren(element))
            {
                if (keep.Contains(child))
                    FindForeground(child);
                else if (child != VideoWallpaper && child != TitleBrandBackground && (underlay || child != AeroGlassHighlight))
                    hide.Add(child);
            }
        }
    }

    static async Task<UiAssetCapture> RenderUiBitmap(string path, FrameworkElement element,
        IReadOnlyList<FrameworkElement>? hide = null, bool isolate = false)
    {
        // 隔离渲染会临时修改子控件状态，按相反顺序恢复，异常时也要执行。
        // Undo temporary changes to child controls in reverse order, even if isolated rendering fails.
        var restore = new Stack<Action>();
        var bitmap = new RenderTargetBitmap();
        var scale = element.XamlRoot.RasterizationScale;
        try
        {
            if (hide != null)
                foreach (var child in hide)
                    SetOpacity(child, 0);
            if (isolate && element.Opacity != 1)
                SetOpacity(element, 1);
            var width = Math.Max(1, (int)Math.Ceiling(element.ActualWidth * scale));
            var height = Math.Max(1, (int)Math.Ceiling(element.ActualHeight * scale));
            await bitmap.RenderAsync(element, width, height);
        }
        catch (ArgumentException) when (isolate)
        {
            try
            {
                await bitmap.RenderAsync(element);
            }
            catch (ArgumentException)
            {
                return UiAssetCapture.Unavailable;
            }
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"XAML bitmap rendering failed for {element.GetType().Name} ({element.Name}).", ex);
        }
        finally
        {
            while (restore.TryPop(out var action))
                action();
        }

        if (bitmap.PixelWidth <= 0 || bitmap.PixelHeight <= 0)
        {
            if (isolate)
                return UiAssetCapture.Transparent;
            throw new InvalidOperationException($"No pixels were available for {element.GetType().Name}.");
        }

        var pixels = (await bitmap.GetPixelsAsync()).ToArray();
        if (isolate)
        {
            var hasAlpha = false;
            for (var i = 3; i < pixels.Length && !hasAlpha; i += 4)
                hasAlpha = pixels[i] != 0;
            if (!hasAlpha)
                return UiAssetCapture.Transparent;
        }
        using var output = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
        var dpi = scale * 96;
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, dpi, dpi, pixels);
        await encoder.FlushAsync();
        using var input = output.GetInputStreamAt(0).AsStreamForRead();
        await using var file = File.Create(path);
        await input.CopyToAsync(file);
        return UiAssetCapture.Written;

        void SetOpacity(FrameworkElement target, double opacity)
        {
            var binding = target.GetBindingExpression(UIElement.OpacityProperty)?.ParentBinding;
            var local = target.ReadLocalValue(UIElement.OpacityProperty);
            restore.Push(() =>
            {
                if (binding != null)
                    target.SetBinding(UIElement.OpacityProperty, binding);
                else if (local is double value)
                    target.Opacity = value;
                else
                    target.ClearValue(UIElement.OpacityProperty);
            });
            target.Opacity = opacity;
        }
    }
}
