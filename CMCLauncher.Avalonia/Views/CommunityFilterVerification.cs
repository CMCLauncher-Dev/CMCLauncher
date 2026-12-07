// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（partial）：社区资源筛选的  UI  验证部分。
//
// Main  window  (partial):  UI  verification  for  community  resource 
// filtering.
// ============================================================================

using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace CMCLauncher.Avalonia.Views;

public sealed partial class MainWindow
{
    // 社区资源筛选 UI 验证：验证资源包与着色器页面的筛选控件布局
    // 及筛选目录（catalog）行为，覆盖以下场景：
    //   1. 资源包筛选：类别、特性、分辨率三个筛选控件必须共享同一行；
    //   2. 着色器加载器：加载器选项必须来自提供商目录（iris / optifine）；
    //   3. 布局对齐：较长的筛选标题不得将控件挤到不同行；
    //   4. 缓存行为：切换已缓存的筛选源不得发出意外的网络请求。
    // 验证结果以 PASS 条目形式追加到 checks 列表；任一断言失败则抛出
    // IOException。无论成功与否，finally 块都会恢复原始的筛选目录。
    //
    // Community resource filter UI verification: verifies the filter
    // control layout and filter catalog behavior on the resource pack and
    // shader pages, covering the following scenarios:
    //   1. Resource pack filters: the category, feature, and resolution
    //      filter controls must share a single row;
    //   2. Shader loaders: loader choices must come from the provider
    //      catalog (iris / optifine);
    //   3. Layout alignment: long filter headings must not push controls
    //      onto different rows;
    //   4. Caching behavior: switching a cached filter source must not
    //      issue unexpected network requests.
    // Verification results are appended to the checks list as PASS entries;
    // any failed assertion throws an IOException. Regardless of success,
    // the finally block restores the original filter catalogs.
    async Task VerifyCommunityFilterParity(List<string> checks)
    {
        // 保存当前筛选目录快照，用于 finally 块中恢复。
        // Save a snapshot of the current filter catalogs for restoration
        // in the finally block.
        var catalogs = filterCatalogs.ToArray();
        // 记录验证前的网络请求计数，用于检测意外的请求。
        // Record the network request count before verification, used to
        // detect unexpected requests.
        var requests = verificationTransport.Requests;
        try
        {
            // 构造资源包筛选目录：包含类别（themed）、特性（pbr）、
            // 分辨率（32x）三组筛选项，无加载器、无排序项。
            // Build the resource pack filter catalog: contains three filter
            // groups — category (themed), feature (pbr), resolution (32x) —
            // with no loaders and no sort items.
            var catalog = new CommunityFilterCatalog(
                [],
                [
                    new("themed", "resourcepack", "categories"),
                    new("pbr", "resourcepack", "features"),
                    new("32x", "resourcepack", "resolutions"),
                ],
                [],
                []
            );
            // 将 Modrinth 资源包目录设为上述目录，CurseForge 设为空目录。
            // Set the Modrinth resource pack catalog to the catalog above
            // and the CurseForge one to an empty catalog.
            filterCatalogs[("modrinth", "resourcepack")] = catalog;
            filterCatalogs[("curseforge", "resourcepack")] = new([], [], [], []);
            // 导航到资源包页面。
            // Navigate to the resource pack page.
            await Navigate("resourcepack");
            // 在页面视觉树中查找 Tag 为 "community-source" 的
            // 社区来源下拉框。
            // Find the community source ComboBox (Tag "community-source")
            // in the page visual tree.
            var source = pageContent
                .GetVisualDescendants()
                .OfType<ComboBox>()
                .Single(c => Equals(c.Tag, "community-source"));
            // 先切换到 CurseForge 再切回 Modrinth，触发筛选目录刷新。
            // Switch to CurseForge and back to Modrinth to trigger a
            // filter catalog refresh.
            source.SelectedItem = "curseforge";
            source.SelectedItem = "modrinth";
            // 收集所有 Tag 以 "community-filter-category-" 开头的
            // 筛选下拉框（类别、特性、分辨率）。
            // Collect all filter ComboBoxes whose Tag starts with
            // "community-filter-category-" (category, feature, resolution).
            var filters = pageContent
                .GetVisualDescendants()
                .OfType<ComboBox>()
                .Where(c => c.Tag?.ToString()?.StartsWith("community-filter-category-") == true)
                .ToArray();
            // 断言 1：必须恰好有 3 个筛选控件，且它们共享同一个
            // 父级行（Parent.Parent 去重后只有 1 个）。
            // Assertion 1: there must be exactly 3 filter controls, and
            // they must share the same parent row (Parent.Parent
            // de-duplicated to a single value).
            if (
                filters.Length != 3
                || filters.Select(c => c.Parent?.Parent).Distinct().Count() != 1
            )
                throw new IOException(
                    "Resource pack category, feature and resolution filters must share one row."
                );
            // 构造着色器筛选目录：包含类别（realistic）、特性（shadows）、
            // 性能影响（high）三组筛选项，以及两个加载器（iris、optifine）。
            // Build the shader filter catalog: contains three filter groups —
            // category (realistic), feature (shadows), performance impact
            // (high) — plus two loaders (iris, optifine).
            filterCatalogs[("modrinth", "shader")] = new(
                [],
                [
                    new("realistic", "shader", "categories"),
                    new("shadows", "shader", "features"),
                    new("high", "shader", "performance impact"),
                ],
                [new("iris", ["shader"]), new("optifine", ["shader"])],
                []
            );
            // CurseForge 着色器目录设为空。
            // Set the CurseForge shader catalog to empty.
            filterCatalogs[("curseforge", "shader")] = new([], [], [], []);
            // 导航到着色器页面。
            // Navigate to the shader page.
            await Navigate("shader");
            // 再次查找社区来源下拉框。
            // Find the community source ComboBox again.
            source = pageContent
                .GetVisualDescendants()
                .OfType<ComboBox>()
                .Single(c => Equals(c.Tag, "community-source"));
            // 先切换到 CurseForge 再切回 Modrinth，触发着色器目录刷新。
            // Switch to CurseForge and back to Modrinth to trigger the
            // shader catalog refresh.
            source.SelectedItem = "curseforge";
            source.SelectedItem = "modrinth";
            // 查找 Tag 为 "community-filter-loader" 的加载器下拉框。
            // Find the loader ComboBox (Tag "community-filter-loader").
            var loaders = pageContent
                .GetVisualDescendants()
                .OfType<ComboBox>()
                .Single(c => Equals(c.Tag, "community-filter-loader"));
            // 断言 2：加载器选项必须包含 iris 和 optifine（来自
            // 提供商目录）。
            // Assertion 2: the loader choices must include iris and
            // optifine (from the provider catalog).
            if (
                !loaders.ItemsSource!.Cast<string>().Contains("iris")
                || !loaders.ItemsSource!.Cast<string>().Contains("optifine")
            )
                throw new IOException("Shader loader choices do not use the provider catalog.");
            // 等待 UI 线程完成后台优先级的布局更新，确保控件位置
            // 已稳定后再测量。
            // Wait for the UI thread to finish background-priority layout
            // updates so control positions are stable before measuring.
            await global::Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(
                () => { },
                global::Avalonia.Threading.DispatcherPriority.Background
            );
            // 重新收集着色器页面的筛选下拉框。
            // Re-collect the shader page filter ComboBoxes.
            filters = pageContent
                .GetVisualDescendants()
                .OfType<ComboBox>()
                .Where(c => c.Tag?.ToString()?.StartsWith("community-filter-category-") == true)
                .ToArray();
            // 获取筛选控件所在的行（Grid），并强制更新布局。
            // Get the row (Grid) containing the filter controls and force
            // a layout update.
            var row = (Grid)filters[0].Parent!.Parent!;
            row.UpdateLayout();
            // 测量所有筛选控件与加载器控件相对于行的 Y 坐标。
            // Measure the Y coordinates of all filter and loader controls
            // relative to the row.
            var heights = filters
                .Append(loaders)
                .Select(c => c.TranslatePoint(default, row)!.Value.Y)
                .ToArray();
            // 断言 3：所有控件的 Y 坐标差值不得超过 1 像素，
            // 即它们必须对齐在同一行（长标题不得挤占新行）。
            // Assertion 3: the Y coordinate spread of all controls must
            // not exceed 1 pixel, i.e. they must be aligned on the same
            // row (long headings must not push onto a new row).
            if (heights.Max() - heights.Min() > 1)
                throw new IOException(
                    "Long filter headings displaced their controls onto different rows."
                );
            // 记录 PASS：着色器加载器元数据与单行对齐的筛选标题。
            // Record PASS: shader loader metadata and aligned single-line
            // filter headings.
            checks.Add("PASS shader loader metadata and aligned single-line filter headings");
            // 断言 4：切换已缓存的筛选源后，网络请求计数不得变化
            // （不得发出意外请求）。
            // Assertion 4: after switching a cached filter source, the
            // network request count must not change (no unexpected
            // requests).
            if (verificationTransport.Requests != requests)
                throw new IOException("Cached filter changes issued unexpected requests.");
            // 记录 PASS：提供商类别分组保持资源包特性与分辨率在同一行。
            // Record PASS: provider category groups preserve resource-pack
            // features and resolutions in one row.
            checks.Add(
                "PASS provider category groups preserve resource-pack features and resolutions in one row"
            );
        }
        finally
        {
            // 恢复原始的筛选目录：先清空，再逐一写回快照中的条目。
            // Restore the original filter catalogs: clear first, then
            // write back each entry from the snapshot.
            filterCatalogs.Clear();
            foreach (var entry in catalogs)
                filterCatalogs.Add(entry.Key, entry.Value);
        }
    }
}
