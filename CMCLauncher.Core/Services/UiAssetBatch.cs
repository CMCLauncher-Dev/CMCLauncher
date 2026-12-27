// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 协调两个桌面前端的逐页导出，在批次清单中记录各视口和失败原因。
// Coordinate page exports across desktop frontends and record captured views and failures in the batch manifest.
// ============================================================================
using System.Text.Json;

namespace CMCLauncher;

public sealed record UiExportView(int Index, double ScrollY, string Manifest);
public sealed record UiExportPage(string Route, IReadOnlyList<UiExportView> Views, string? Error);
public sealed record UiExportBatchResult(string Directory, int Completed, int Failed, bool Cancelled);

public static class UiAssetBatch
{
    public const string Label = "Export all pages";
    public const string Hint = "Export pages and their scrolling content to one folder. Press Esc to stop.";

    public static IEnumerable<string> Routes(bool winUi, IEnumerable<string> plugins, bool hasInstance, bool hasSchematics)
    {
        var groups = LauncherNavigation.VisibleGroups(developerMode: true);
        var routes = new[] { "home", "instances", "tasks", "logs" }
            .Concat(groups.SelectMany(group => group.Entries)
                .Select(entry => winUi ? entry.WinUIRoute : entry.AvaloniaRoute))
            .Concat(new[] { "frpc", "terracotta", winUi ? "minecraft-pfp" : "pfp", "datapack-generator",
                "instance-transfer", "seed-map", "banner-designer", "command-generator" });
        if (hasInstance)
        {
            var sections = new[] { "overview", "worlds", "mod", "resourcepack", "datapack", "shader" };
            routes = routes.Concat(sections.Select(section => "instance-settings:" + section));
            if (hasSchematics)
                routes = routes.Append("instance-settings:schematics");
            if (winUi)
                routes = routes.Append("modpack-export");
        }
        return routes.Concat(plugins.Select(id => "plugin:" + id)).Distinct(StringComparer.Ordinal);
    }

    public static async Task<UiExportBatchResult> WriteAsync(
        string destination, IEnumerable<string> routes,
        Func<string, Task> navigate, Func<double> offset, Func<double> scrollHeight, Func<double> viewportHeight,
        Func<double, Task> scroll, Func<string, string, Task<string>> capture,
        CancellationToken token)
    {
        var directory = Path.Combine(destination, $"launcher-ui-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var pages = new List<UiExportPage>();
        var cancelled = false;
        foreach (var route in routes)
        {
            var views = new List<UiExportView>();
            string? error = null;
            try
            {
                token.ThrowIfCancellationRequested();
                await navigate(route);
                token.ThrowIfCancellationRequested();
                await scroll(0);
                // 以页面打开时的可滚动范围为上限，防止无限加载的列表让导出无法结束。
                // Bound the sweep to the content available when the page opens. Infinite feeds can grow on scroll.
                var end = scrollHeight();
                do
                {
                    token.ThrowIfCancellationRequested();
                    var y = offset();
                    var output = await capture(directory, route);
                    views.Add(new(views.Count, y, Path.GetRelativePath(directory, Path.Combine(output, "page.json")).Replace('\\', '/')));
                    if (y >= end - .5 || viewportHeight() <= 0)
                        break;
                    var reachableEnd = Math.Min(end, scrollHeight());
                    if (y >= reachableEnd - .5)
                        break;
                    // 相邻截图保留约 15% 的重叠区域，便于辨认跨视口的控件。
                    // Overlap adjacent captures by about 15% so controls spanning two views remain recognizable.
                    var target = Math.Min(reachableEnd, y + Math.Max(1, viewportHeight() * .85));
                    await scroll(target);
                    if (offset() <= y + .5)
                    {
                        if (y < Math.Min(end, scrollHeight()) - .5)
                            error = "The page stopped scrolling before the last viewport.";
                        break;
                    }
                } while (true);
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
            if (views.Count != 0 || error != null)
                pages.Add(new(route, views, error));
            if (cancelled)
                break;
        }

        // 取消时仍写入已完成的视口，并在清单中标记本批次未完成。
        // On cancellation, keep captured views and mark the batch as incomplete.
        await using var manifest = File.Create(Path.Combine(directory, "batch.json"));
        await JsonSerializer.SerializeAsync(manifest, new
        {
            version = 1, cancelled, pages,
            scope = "Launcher and enabled toolbox pages, with scroll positions available at page load. Instance sections use the current instance. Record-specific detail pages, modal dialogs and separately scrolling panes require opening them manually.",
        }, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        return new(directory, pages.Count(page => page.Error == null), pages.Count(page => page.Error != null), cancelled);
    }
}
