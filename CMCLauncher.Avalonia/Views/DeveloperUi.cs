// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 遍历可视树，记录控件层级和布局，将可绘制图层导出为矢量图或位图。
// Walk the visual tree, record layout and hierarchy, and export painted layers as vectors or bitmaps.
// ============================================================================
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace CMCLauncher.Avalonia.Views;

public sealed partial class MainWindow
{
    Grid exportShell = null!;
    bool exportingUi;
    ScrollViewer uiExportScroll = null!;
    CancellationTokenSource? uiBatchCancellation;

    void InitializeUiExport(Grid shell)
    {
        exportShell = shell;
        AddHandler(KeyDownEvent, OnUiExportKey, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    Control DeveloperUiPage()
    {
        var instructions = T(Ui(UiAssetExport.Instructions));
        instructions.TextWrapping = TextWrapping.Wrap;
        var export = new Button { Content = Ui("Export current view") };
        export.Click += async (_, _) => await ExportUi();
        var batch = new Button { Content = Ui(UiAssetBatch.Label), Tag = "export-all-pages" };
        batch.Click += async (_, _) => await ExportAllUiPages();
        var hint = T(Ui(UiAssetBatch.Hint));
        hint.TextWrapping = TextWrapping.Wrap;
        var card = Card(Stack(instructions, Stack(export, batch), hint));
        card.VerticalAlignment = VerticalAlignment.Top;
        return card;
    }

    async void OnUiExportKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && uiBatchCancellation is { } batch)
        {
            e.Handled = true;
            batch.Cancel();
            return;
        }
        if (e.Key != Key.E || e.KeyModifiers != (KeyModifiers.Control | KeyModifiers.Shift)
            || !session.Store.Config.Settings.DeveloperMode || exportingUi)
            return;
        e.Handled = true;
        await ExportUi();
    }

    async Task ExportUi()
    {
        if (exportingUi || !session.Store.Config.Settings.DeveloperMode)
            return;

        exportingUi = true;
        try
        {
            var modes = new ComboBox
            {
                ItemsSource = new[] { Ui("Export page"), Ui("Export selected controls"), Ui("Export reference image") },
                SelectedIndex = 0,
            };
            var inspectedRoute = route;
            // 先记录可选控件，用户完成选择后再对照当前可视树检查。
            // Record candidate controls before selection and compare them with the live visual tree afterward.
            var candidates = DescribeUi();
            var controls = new ListBox { SelectionMode = SelectionMode.Multiple, Height = 240 };
            controls.ItemsSource = candidates.Select(x => x.Layer).ToArray();
            var selection = Stack(T(Ui(UiAssetExport.ScopeHint)), controls);
            selection.IsVisible = false;
            modes.SelectionChanged += (_, _) => selection.IsVisible = modes.SelectedIndex == 1;
            if (!await Dialog(Ui(UiAssetExport.ToolLabel), Stack(modes, selection), true, confirmLabel: Ui("Export")))
                return;

            var selected = modes.SelectedIndex == 1
                ? controls.SelectedItems!.Cast<UiAssetLayer>().Select(x => x.Id).ToHashSet()
                : null;
            if (selected is { Count: 0 })
            {
                ShowToast(Ui("Select at least one control."));
                return;
            }

            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = Ui("Choose export folder"),
                AllowMultiple = false,
            });
            if (folders.FirstOrDefault()?.TryGetLocalPath() is not { } destination)
                return;

            var sources = DescribeUi();
            if (route != inspectedRoute || selected != null && !UiAssetExport.SelectionStillExists(candidates, sources, selected))
            {
                ShowToast(Ui("The page changed. Open the export again."));
                return;
            }
            var result = await WriteUiExport(destination, sources, selected, modes.SelectedIndex == 2);
            ShowToast($"{Ui("Export completed")} · {result}");
        }
        catch (Exception ex)
        {
            ShowToast($"{Ui("Export failed")} · {ex.Message}");
            session.Log("ERROR", ex.ToString());
        }
        finally
        {
            exportingUi = false;
        }
    }

    Task<string> WriteUiExport(string destination, IReadOnlyList<UiAssetSource> sources,
        IReadOnlySet<int>? selected, bool referenceOnly, string? exportRoute = null, Action? validate = null)
    {
        var size = scaling.Bounds.Size;
        // 由前端提供布局和渲染回调，共享导出器负责筛选图层和写入文件。
        // The frontend supplies layout and rendering callbacks. The shared exporter filters layers and writes files.
        return UiAssetExport.WriteAsync(destination, exportRoute ?? route, "avalonia", size.Width, size.Height,
            RenderScaling, sources, selected, referenceOnly,
            path => RenderUiShell(path, false), path => RenderUiShell(path, true),
            ["Native title bars, desktop backdrop, unsupported clip geometries and compositor-only effects are outside the client rendering capture."],
            aeroHighlight.IsVisible && aeroHighlight.Opacity > 0 ? path => RenderUiShell(path, true, underlay: true) : null,
            validate);
    }

    List<UiAssetSource> DescribeUi()
    {
        var result = new List<UiAssetSource>();
        foreach (var child in exportShell.GetVisualChildren().OrderBy(x => x.ZIndex))
            if (!IsUiBackground(child))
                Visit(child, null, 0, new Rect(scaling.Bounds.Size));
        return result;

        void Visit(Visual visual, int? parent, int depth, Rect viewport)
        {
            if (!visual.IsVisible || visual.Opacity <= 0 || visual.TransformToVisual(scaling) is not { } matrix)
                return;

            var size = visual.Bounds.Size;
            var transform = new UiAssetTransform(matrix.M11, matrix.M12, matrix.M21, matrix.M22, matrix.M31, matrix.M32);
            var bounds = UiAssetExport.Bounds(transform, size.Width, size.Height);
            var rectangle = new Rect(bounds.X, bounds.Y, bounds.Width, bounds.Height);
            if (visual.ClipToBounds)
                viewport = viewport.Intersect(rectangle);
            if (visual.Clip is { } geometry)
                viewport = viewport.Intersect(geometry.Bounds.TransformToAABB(matrix));
            if (viewport.Width <= 0 || viewport.Height <= 0)
                return;

            var owner = visual as Control;
            var text = (visual as TextBlock)?.Text;
            var name = owner == null ? null : global::Avalonia.Automation.AutomationProperties.GetName(owner);
            if (string.IsNullOrWhiteSpace(name))
                name = (visual as StyledElement)?.Name ?? owner?.Tag as string ?? visual.GetType().Name;
            var children = visual.GetVisualChildren().OrderBy(x => x.ZIndex).ToArray();
            var paints = size.Width > 0 && size.Height > 0 && rectangle.Intersects(viewport) && HasUiPaint(visual);
            if (!paints && children.Length == 0)
                return;
            var vector = paints && visual.OpacityMask == null && visual.Effect == null ? AvaloniaVector(visual, size) : null;
            var contentBounds = new Rect(size);
            var shadows = visual switch
            {
                Border border => border.BoxShadow,
                ContentPresenter presenter => presenter.BoxShadow,
                _ => default,
            };
            var assetBounds = shadows.Count == 0 ? contentBounds : shadows.TransformBounds(contentBounds).Union(contentBounds);
            var id = result.Count + 1;
            result.Add(new(new UiAssetLayer(id, parent, name, visual.GetType().Name, depth, visual.ZIndex,
                bounds, size.Width, size.Height, transform, visual.Opacity,
                visual.ClipToBounds ? new(0, 0, size.Width, size.Height) : null,
                visual.Clip is { } explicitClip ? GeometryMarkup(explicitClip) : null,
                visual.Effect?.GetType().Name, text,
                AssetBounds: assetBounds == contentBounds ? null :
                    new(assetBounds.X, assetBounds.Y, assetBounds.Width, assetBounds.Height)),
                vector, paints && vector == null ? path => RenderUiVisual(path, visual, contentBounds, assetBounds) : null, visual));
            foreach (var child in children)
                Visit(child, id, depth + 1, viewport);
        }
    }

    bool IsUiBackground(Visual visual) => visual == wallpaper
        || visual is Border { Background: var brush, IsHitTestVisible: false } && brush == wallpaperTint;

    static bool HasUiPaint(Visual visual) => visual switch
    {
        Border border => border.Background != null || border.BorderBrush != null || border.BoxShadow != default,
        ContentPresenter presenter => presenter.Background != null || presenter.BorderBrush != null || presenter.BoxShadow != default,
        Panel panel when panel.GetType().GetMethod(nameof(Visual.Render))?.DeclaringType == typeof(Panel) => panel.Background != null,
        TextBlock text => text.Background != null || !string.IsNullOrEmpty(text.Text) || text.Inlines?.Count > 0,
        _ => visual.GetType().GetMethod(nameof(Visual.Render))?.DeclaringType != typeof(Visual),
    };

    static XElement? AvaloniaVector(Visual visual, Size size)
    {
        switch (visual)
        {
            case Border border when border.BoxShadow == default:
                return Surface(border.Background, border.BorderBrush, border.BorderThickness, border.CornerRadius, border.BackgroundSizing);
            case ContentPresenter presenter when presenter.BoxShadow == default:
                return Surface(presenter.Background, presenter.BorderBrush, presenter.BorderThickness,
                    presenter.CornerRadius, presenter.BackgroundSizing);
            case Panel panel:
                return Surface(panel.Background, null, default, default, default);
            case Shape shape when shape.RenderedGeometry is { } geometry && SvgGeometry(geometry) is { } drawing:
                if (!TryPaint(shape.Fill, "fill", out var shapeFill) || !TryPaint(shape.Stroke, "stroke", out var stroke))
                    return null;
                UiAssetExport.Shape(drawing, shapeFill?.Value, stroke?.Value, shape.StrokeThickness,
                    shape.StrokeLineCap.ToString(), shape.StrokeJoin.ToString(), shape.StrokeDashArray, shape.StrokeDashOffset);
                drawing.SetAttributeValue("stroke-miterlimit", UiAssetExport.Number(shape.StrokeMiterLimit));
                if (geometry.Transform?.Value is { } matrix && matrix != Matrix.Identity)
                {
                    drawing.SetAttributeValue("transform", SvgMatrix(matrix));
                    drawing.SetAttributeValue("vector-effect", "non-scaling-stroke");
                }
                return UiAssetExport.WithPaint(drawing, shapeFill, stroke);
            case TextBlock text when text is not SelectableTextBlock && text.Text is { Length: > 0 } value
                && text.Foreground is ISolidColorBrush foreground && text.Background == null
                && text.Inlines?.Count is null or 0 && text.TextAlignment != TextAlignment.Justify
                && text.FlowDirection == FlowDirection.LeftToRight && text.LetterSpacing == 0
                && (text.TextDecorations?.Count ?? 0) == 0 && text.FontStretch == FontStretch.Normal
                && Paint(foreground) is { } fill:
                var family = text.FontFamily.Name;
                if (family.Contains("Icon", StringComparison.OrdinalIgnoreCase) || value.Any(c =>
                    char.IsSurrogate(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.PrivateUse))
                    return null;
                var group = new XElement("g");
                var y = text.Padding.Top;
                foreach (var line in text.TextLayout.TextLines)
                {
                    if (line.HasCollapsed || line.HasOverflowed)
                        return null;
                    if (line.FirstTextSourceIndex >= value.Length)
                        break;
                    var length = Math.Min(line.Length, value.Length - line.FirstTextSourceIndex);
                    var lineText = value.Substring(line.FirstTextSourceIndex, length).TrimEnd('\r', '\n');
                    if (lineText.Length > 0)
                        group.Add(UiAssetExport.Text(lineText, text.Padding.Left + line.Start, y + line.Baseline,
                            family, text.FontSize, (int)text.FontWeight, text.FontStyle != FontStyle.Normal, fill));
                    y += line.Height;
                }
                return group.HasElements ? group : null;
            default:
                return null;
        }

        XElement? Surface(IBrush? background, IBrush? border, Thickness t, CornerRadius radius, BackgroundSizing sizing)
        {
            if (radius.TopLeft != radius.TopRight || radius.TopLeft != radius.BottomLeft || radius.TopLeft != radius.BottomRight
                || radius.TopLeft > 0 && (t.Left != t.Top || t.Left != t.Right || t.Left != t.Bottom)
                || !TryPaint(background, "background", out var fill) || !TryPaint(border, "border", out var stroke))
                return null;
            var surface = UiAssetExport.Surface(size.Width, size.Height, fill?.Value, stroke?.Value,
                t.Left, t.Top, t.Right, t.Bottom, radius.TopLeft, sizing switch
                {
                    BackgroundSizing.InnerBorderEdge => 1,
                    BackgroundSizing.CenterBorder => .5,
                    _ => 0,
                });
            return surface == null ? null : UiAssetExport.WithPaint(surface, fill, stroke);
        }
    }

    static string? GeometryMarkup(Geometry geometry)
    {
        var drawing = SvgGeometry(geometry);
        if (drawing != null && geometry.Transform?.Value is { } matrix && matrix != Matrix.Identity)
            drawing.SetAttributeValue("transform", SvgMatrix(matrix));
        return drawing?.ToString(SaveOptions.DisableFormatting);
    }

    static string SvgMatrix(Matrix matrix) => "matrix(" + string.Join(" ",
        new[] { matrix.M11, matrix.M12, matrix.M21, matrix.M22, matrix.M31, matrix.M32 }.Select(UiAssetExport.Number)) + ")";

    static XElement? SvgGeometry(Geometry geometry)
    {
        if (geometry is PathGeometry path && path.Figures != null && path.Figures.All(f => f.IsFilled))
            return new XElement("path", new XAttribute("d", string.Join(" ", path.Figures)),
                new XAttribute("fill-rule", path.FillRule == FillRule.EvenOdd ? "evenodd" : "nonzero"));
        if (geometry is RectangleGeometry rectangle)
        {
            var drawing = UiAssetExport.Rect(rectangle.Rect.X, rectangle.Rect.Y, rectangle.Rect.Width,
                rectangle.Rect.Height, rectangle.RadiusX, "none");
            drawing.SetAttributeValue("ry", UiAssetExport.Number(rectangle.RadiusY));
            return drawing;
        }
        if (geometry is EllipseGeometry ellipse)
        {
            var radii = ellipse.Rect != default ? ellipse.Rect.Size / 2 : new Size(ellipse.RadiusX, ellipse.RadiusY);
            var center = ellipse.Rect != default ? ellipse.Rect.Center : ellipse.Center;
            return new XElement("ellipse", new XAttribute("cx", UiAssetExport.Number(center.X)),
                new XAttribute("cy", UiAssetExport.Number(center.Y)), new XAttribute("rx", UiAssetExport.Number(radii.Width)),
                new XAttribute("ry", UiAssetExport.Number(radii.Height)));
        }
        if (geometry is LineGeometry line)
            return new XElement("line", new XAttribute("x1", UiAssetExport.Number(line.StartPoint.X)),
                new XAttribute("y1", UiAssetExport.Number(line.StartPoint.Y)), new XAttribute("x2", UiAssetExport.Number(line.EndPoint.X)),
                new XAttribute("y2", UiAssetExport.Number(line.EndPoint.Y)));
        return null;
    }

    static bool TryPaint(IBrush? brush, string id, out UiAssetPaint? paint)
    {
        paint = null;
        if (brush == null)
            return true;
        if (brush is ISolidColorBrush)
        {
            if (Paint(brush) is { } color)
                paint = new(color);
            return true;
        }
        if (brush is not ILinearGradientBrush gradient || gradient.Transform != null
            || gradient.StartPoint.Unit != gradient.EndPoint.Unit)
            return false;
        var start = gradient.StartPoint.Point;
        var end = gradient.EndPoint.Point;
        paint = UiAssetExport.LinearGradient(id, start.X, start.Y, end.X, end.Y,
            gradient.StartPoint.Unit == RelativeUnit.Relative, gradient.SpreadMethod.ToString(),
            gradient.GradientStops.Select(x => (x.Offset, x.Color.A, x.Color.R, x.Color.G, x.Color.B)), gradient.Opacity);
        return true;
    }

    static string? Paint(IBrush? brush) => brush is ISolidColorBrush solid
        ? UiAssetExport.Color(solid.Color.A, solid.Color.R, solid.Color.G, solid.Color.B, solid.Opacity) : null;

    Task<UiAssetCapture> RenderUiVisual(string path, Visual visual, Rect contentBounds, Rect assetBounds)
    {
        using var bitmap = NewUiBitmap(assetBounds.Size);
        using (var context = bitmap.CreateDrawingContext())
        {
            using var translate = context.PushTransform(Matrix.CreateTranslation(-assetBounds.X, -assetBounds.Y));
            using var mask = visual.OpacityMask is { } brush ? context.PushOpacityMask(brush, contentBounds) : default;
            visual.Render(context);
        }
        bitmap.Save(path);
        return Task.FromResult(UiAssetCapture.Written);
    }

    Task RenderUiShell(string path, bool blank, bool underlay = false)
    {
        var children = blank ? exportShell.GetVisualChildren()
            .Where(x => !IsUiBackground(x) && (underlay || x != aeroHighlight)).ToArray() : [];
        // 先保存子控件的透明度，截取窗口背景后恢复原有视觉状态。
        // Save child opacity values so the original view can be restored after capturing the backdrop.
        var opacity = children.Select(x => x.Opacity).ToArray();
        var background = exportShell.Background;
        try
        {
            exportShell.SetCurrentValue(Panel.BackgroundProperty, Background);
            foreach (var child in children)
                child.SetCurrentValue(Visual.OpacityProperty, 0d);
            using var bitmap = NewUiBitmap(scaling.Bounds.Size);
            bitmap.Render(scaling);
            bitmap.Save(path);
            return Task.CompletedTask;
        }
        finally
        {
            exportShell.SetCurrentValue(Panel.BackgroundProperty, background);
            for (var i = 0; i < children.Length; i++)
                children[i].SetCurrentValue(Visual.OpacityProperty, opacity[i]);
        }
    }

    RenderTargetBitmap NewUiBitmap(Size size)
    {
        var scale = RenderScaling;
        return new RenderTargetBitmap(new PixelSize(Math.Max(1, (int)Math.Ceiling(size.Width * scale)),
            Math.Max(1, (int)Math.Ceiling(size.Height * scale))), new Vector(96 * scale, 96 * scale));
    }
}
