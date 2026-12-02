// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 工具箱页面过滤辅助：提供分类定义、路由到分类的映射以及搜索词匹配。
//
// Toolbox  page  filtering  helpers:  provides  category  definitions, 
// route-to-category  mapping,  and  search-term  matching.
// ============================================================================

namespace CMCLauncher;

/// <summary>
/// Filtering helpers for the toolbox page: category definitions,
/// route-to-category mapping, and search-term matching.
/// </summary>
public static class ToolboxFilter
{
    /// <summary>Display names of the toolbox categories, in order.</summary>
    public static IReadOnlyList<string> Categories { get; } =
        Array.AsReadOnly(
            new[] { "All", "Network", "Creation tools", "World tools", "Instance tools" }
        );

    /// <summary>Maps a toolbox route to its category index (0 = All).</summary>
    public static int Category(string route) =>
        route switch
        {
            "frpc" or "terracotta" => 1,
            "minecraft-pfp" or "pfp" or "datapack-generator" or "command-generator" or "banner-designer" => 2,
            "seed-map" => 3,
            "instance-transfer" => 4,
            _ => 0,
        };

    /// <summary>Splits a search query into individual terms, ignoring empty entries.</summary>
    public static string[] SearchTerms(string? text) =>
        (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// Returns true when an item matches the selected category and every search term
    /// (case-insensitive substring match against the item's searchable text).
    /// </summary>
    public static bool Matches(
        int selectedCategory,
        int category,
        string[] terms,
        string searchableText
    ) =>
        (selectedCategory <= 0 || selectedCategory == category)
        && terms.All(term =>
            searchableText.Contains(term, StringComparison.CurrentCultureIgnoreCase)
        );
}