// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 定义跨前端的图层格式，将页面清单和图形资源写入同一个导出目录。
// Define the shared layer format and export the page manifest with its graphics.
// ============================================================================
using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;

namespace CMCLauncher;

public sealed record UiAssetRect(double X, double Y, double Width, double Height);

public sealed record UiAssetTransform(double A, double B, double C, double D, double X, double Y);

public sealed record UiAssetLayer(
    int Id, int? ParentId, string Name, string Type, int Depth, int ZIndex,
    UiAssetRect Bounds, double Width, double Height, UiAssetTransform Transform,
    double Opacity, UiAssetRect? Clip, string? ClipPath, string? Effect, string? Text,
    string? Asset = null, UiAssetRect? AssetBounds = null, string? CaptureStatus = null)
{
    public override string ToString() => new string(' ', Depth * 2) + $"{Id}  {Name}  ·  {Type}";
}

public sealed record UiAssetSource(UiAssetLayer Layer, XElement? Vector, Func<string, Task<UiAssetCapture>>? Raster, object Identity);

public enum UiAssetCapture { Written, Transparent, Unavailable }

public sealed record UiAssetPaint(string Value, XElement? Definition = null);

public static class UiAssetExport
{
    public const string ModeLabel = "Developer mode";
    public const string ToolLabel = "Developer UI";
    public const string Instructions = "Open the page you want to export, then press Ctrl+Shift+E. The export uses the current window size and scroll position.";
    public const string ScopeHint = "Select one or more controls to export them with their child layers.";

    // SVG 数字固定使用小数点，不随系统区域设置变化。
    // Keep SVG decimal separators independent of the system locale.
    public static string Number(double value) => value.ToString("0.########", CultureInfo.InvariantCulture);

    public static UiAssetRect Bounds(UiAssetTransform matrix, double width, double height)
    {
        var xs = new[] { 0d, width * matrix.A, height * matrix.C, width * matrix.A + height * matrix.C };
        var ys = new[] { 0d, width * matrix.B, height * matrix.D, width * matrix.B + height * matrix.D };
        return new(matrix.X + xs.Min(), matrix.Y + ys.Min(), xs.Max() - xs.Min(), ys.Max() - ys.Min());
    }

    public static bool SelectionStillExists(IReadOnlyList<UiAssetSource> before,
        IReadOnlyList<UiAssetSource> after, IReadOnlySet<int> selection) =>
        selection.All(id => id <= after.Count && ReferenceEquals(before[id - 1].Identity, after[id - 1].Identity));

    public static UiAssetPaint LinearGradient(string id, double x1, double y1, double x2, double y2,
        bool relative, string spread, IEnumerable<(double Offset, byte A, byte R, byte G, byte B)> stops, double opacity)
    {
        var definition = new XElement("linearGradient", new XAttribute("id", id),
            new XAttribute("gradientUnits", relative ? "objectBoundingBox" : "userSpaceOnUse"),
            new XAttribute("x1", Number(x1)), new XAttribute("y1", Number(y1)),
            new XAttribute("x2", Number(x2)), new XAttribute("y2", Number(y2)),
            new XAttribute("spreadMethod", spread.ToLowerInvariant()));
        foreach (var (offset, a, r, g, b) in stops)
            definition.Add(new XElement("stop", new XAttribute("offset", Number(Math.Clamp(offset, 0, 1))),
                new XAttribute("stop-color", $"#{r:X2}{g:X2}{b:X2}"),
                new XAttribute("stop-opacity", Number(a / 255d * opacity))));
        return new($"url(#{id})", definition);
    }

    public static XElement WithPaint(XElement drawing, params UiAssetPaint?[] paints)
    {
        var definitions = paints.Select(paint => paint?.Definition).OfType<XElement>().ToArray();
        return definitions.Length == 0 ? drawing : new XElement("g", new XElement("defs", definitions), drawing);
    }

    public static XElement Shape(XElement geometry, string? fill, string? stroke, double thickness,
        string cap, string join, IEnumerable<double>? dashes = null, double dashOffset = 0)
    {
        geometry.SetAttributeValue("fill", fill ?? "none");
        if (stroke != null && thickness > 0)
        {
            geometry.SetAttributeValue("stroke", stroke);
            geometry.SetAttributeValue("stroke-width", Number(thickness));
            geometry.SetAttributeValue("stroke-linecap", cap.ToLowerInvariant() is "flat" ? "butt" : cap.ToLowerInvariant());
            geometry.SetAttributeValue("stroke-linejoin", join.ToLowerInvariant());
            if (dashes?.ToArray() is { Length: > 0 } pattern)
            {
                geometry.SetAttributeValue("stroke-dasharray", string.Join(" ", pattern.Select(d => Number(d * thickness))));
                geometry.SetAttributeValue("stroke-dashoffset", Number(dashOffset * thickness));
            }
        }
        return geometry;
    }

    public static XElement? Surface(double width, double height, string? background,
        string? border, double left, double top, double right, double bottom, double radius, double backgroundInset = 0)
    {
        if (background == null && border == null)
            return null;
        var group = new XElement("g");
        if (background != null)
        {
            var x = left * backgroundInset;
            var y = top * backgroundInset;
            group.Add(Rect(x, y, Math.Max(0, width - x - right * backgroundInset),
                Math.Max(0, height - y - bottom * backgroundInset), Math.Max(0, radius - x), background));
        }
        if (border != null && left > 0 && left == top && left == right && left == bottom)
        {
            var outline = Rect(left / 2, left / 2, Math.Max(0, width - left), Math.Max(0, height - left),
                Math.Max(0, radius - left / 2), "none");
            outline.SetAttributeValue("stroke", border);
            outline.SetAttributeValue("stroke-width", Number(left));
            group.Add(outline);
        }
        else if (border != null)
        {
            if (left > 0) group.Add(Rect(0, 0, left, height, 0, border));
            if (top > 0) group.Add(Rect(left, 0, Math.Max(0, width - left - right), top, 0, border));
            if (right > 0) group.Add(Rect(width - right, 0, right, height, 0, border));
            if (bottom > 0) group.Add(Rect(left, height - bottom, Math.Max(0, width - left - right), bottom, 0, border));
        }
        return group;
    }

    public static XElement Rect(double x, double y, double width, double height, double radius, string fill) =>
        new("rect", new XAttribute("x", Number(x)), new XAttribute("y", Number(y)),
            new XAttribute("width", Number(width)), new XAttribute("height", Number(height)),
            new XAttribute("rx", Number(radius)), new XAttribute("fill", fill));

    public static XElement Text(string text, double x, double baseline, string font, double size,
        int weight, bool italic, string fill) =>
        new("text", new XAttribute("x", Number(x)), new XAttribute("y", Number(baseline)),
            new XAttribute("font-family", font), new XAttribute("font-size", Number(size)),
            new XAttribute("font-weight", weight), new XAttribute("font-style", italic ? "italic" : "normal"),
            new XAttribute("fill", fill), new XAttribute(XNamespace.Xml + "space", "preserve"), text);

    public static string? Color(byte a, byte r, byte g, byte b, double opacity)
    {
        var alpha = a / 255d * opacity;
        if (alpha <= 0)
            return null;
        return alpha >= 1 ? $"#{r:X2}{g:X2}{b:X2}" : $"rgba({r},{g},{b},{Number(alpha)})";
    }

    public static async Task<string> WriteAsync(string destination, string page, string framework,
        double width, double height, double scale, IReadOnlyList<UiAssetSource> sources,
        IReadOnlySet<int>? selected, bool referenceOnly, Func<string, Task> reference,
        Func<string, Task> blank, string[] limitations, Func<string, Task>? underlay = null, Action? validate = null, double cornerRadius = 0)
    {
        var pageName = new string(page.Select(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_' ? c : '_').Take(80).ToArray());
        var pageDirectory = Path.Combine(destination, "page-" + pageName);
        Directory.CreateDirectory(pageDirectory);
        var exportName = $"{framework}-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}";
        var staging = Path.Combine(pageDirectory, "." + exportName);
        var output = Path.Combine(pageDirectory, exportName);
        Directory.CreateDirectory(staging);
        try
        {
            await reference(Path.Combine(staging, "reference.png"));
            var layers = new List<UiAssetLayer>();
            if (!referenceOnly)
            {
                validate?.Invoke();
                await blank(Path.Combine(staging, "blank.png"));
                if (underlay != null)
                    await underlay(Path.Combine(staging, "underlay.png"));
                Directory.CreateDirectory(Path.Combine(staging, "assets"));
                var included = selected == null ? null : new HashSet<int>(selected);
                var parents = sources.ToDictionary(s => s.Layer.Id, s => s.Layer.ParentId);
                if (included != null)
                {
                    foreach (var source in sources)
                        if (source.Layer.ParentId is int parent && included.Contains(parent))
                            included.Add(source.Layer.Id);
                }

                foreach (var source in sources)
                {
                    validate?.Invoke();
                    var layer = source.Layer;
                    string? asset = null;
                    string? captureStatus = null;
                    if ((included == null || included.Contains(layer.Id)) && (source.Vector != null || source.Raster != null))
                    {
                        var label = new string(layer.Name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '-')
                            .Take(50).ToArray()).Trim('-');
                        var assetName = $"assets/{layer.Id:D5}-{(label.Length == 0 ? layer.Type : label)}";
                        if (source.Vector != null)
                        {
                            asset = assetName + ".svg";
                            SaveSvg(Path.Combine(staging, asset), layer, source.Vector);
                        }
                        else if (source.Raster != null)
                        {
                            asset = assetName + ".png";
                            var capture = await source.Raster(Path.Combine(staging, asset));
                            if (capture != UiAssetCapture.Written)
                            {
                                asset = null;
                                captureStatus = capture == UiAssetCapture.Transparent ? "transparent" : "unavailable";
                            }
                        }
                    }
                    layers.Add(layer with { Asset = asset, CaptureStatus = captureStatus });
                }
                if (included != null)
                {
                    // 保留选中图层的祖先节点，使导出后仍可追溯坐标变换和裁剪关系。
                    // Retain ancestors so transforms and clipping remain traceable in a partial export.
                    foreach (var id in included.ToArray())
                        for (var parent = parents[id]; parent != null && included.Add(parent.Value); parent = parents[parent.Value]) { }
                    layers.RemoveAll(layer => !included.Contains(layer.Id));
                }
            }

            await using (var json = File.Create(Path.Combine(staging, "page.json")))
                await JsonSerializer.SerializeAsync(json, new
                {
                    version = 1, page, framework, width, height, scale, units = "dip",
                    coordinateSpace = "client", cornerRadius, mode = referenceOnly ? "reference" : selected == null ? "page" : "selection",
                    reference = "reference.png", blank = referenceOnly ? null : "blank.png",
                    compositeBase = referenceOnly ? null : underlay == null ? "blank.png" : "underlay.png",
                    paintOrder = "ascending layer id; apply parent opacity and local clip to each subtree",
                    limitations, layers,
                }, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
            validate?.Invoke();
            // 等资源和清单全部写完，再让调用方看到最终目录。
            // Publish the final directory only after all assets and the manifest have been written.
            Directory.Move(staging, output);
            return output;
        }
        catch
        {
            Directory.Delete(staging, recursive: true);
            throw;
        }
    }

    static void SaveSvg(string path, UiAssetLayer layer, XElement content)
    {
        XNamespace ns = "http://www.w3.org/2000/svg";
        var drawing = new XElement(content);
        foreach (var element in drawing.DescendantsAndSelf())
            element.Name = ns + element.Name.LocalName;
        new XElement(ns + "svg", new XAttribute("width", Number(layer.Width)),
            new XAttribute("height", Number(layer.Height)),
            new XAttribute("viewBox", $"0 0 {Number(layer.Width)} {Number(layer.Height)}"), drawing).Save(path);
    }
}
