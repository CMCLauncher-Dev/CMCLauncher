namespace CMCLauncher;

/// <summary>
/// 种子地图上的一个世界坐标点（X/Z 方块坐标）。
/// </summary>
/// <summary>
/// A world coordinate point on the seed map (X/Z block coordinates).
/// </summary>
public readonly record struct SeedMapPoint(int X, int Z);

/// <summary>
/// 种子地图上预测出的一个结构位置：世界坐标 + 结构类型索引（对应 SeedMap.StructureNames）。
/// </summary>
/// <summary>
/// A predicted structure location on the seed map: world coordinates plus
/// a structure type index (corresponding to SeedMap.StructureNames).
/// </summary>
public readonly record struct SeedMapStructure(int X, int Z, int Type);

// 种子地图原生渲染能力，由平台宿主通过 LauncherPlatform.Current.SeedMapNative 提供。
// 原生库在应用前端（WinUI/Avalonia）引用 SeedMap.targets 构建，Core 保持可移植。
// Native seed map rendering capability, provided by the platform host via
// LauncherPlatform.Current.SeedMapNative. The native library is built by
// the app front ends (WinUI/Avalonia) referencing SeedMap.targets, keeping
// Core portable.
public interface ISeedMapNative
{
    /// <summary>
    /// 渲染指定种子/版本/维度下的区块生物群系与结构位置。
    /// 像素写入 <paramref name="pixels"/>（BGRA），生物群系 ID 写入 <paramref name="biomes"/>，
    /// 结构位置写入 <paramref name="positions"/>（最多 <paramref name="capacity"/> 个）。
    /// 返回写入的结构数量；负数表示生成失败。
    /// </summary>
    /// <summary>
    /// Renders chunk biomes and structure locations for the given
    /// seed/version/dimension. Pixels are written to <paramref name="pixels"/>
    /// (BGRA), biome IDs to <paramref name="biomes"/>, and structure
    /// locations to <paramref name="positions"/> (up to
    /// <paramref name="capacity"/> entries). Returns the number of
    /// structures written; a negative value means generation failed.
    /// </summary>
    int Render(
        int version,
        ulong seed,
        int x,
        int z,
        int scale,
        int width,
        int height,
        int dimension,
        int structureType,
        byte[] pixels,
        byte[] biomes,
        SeedMapStructure[] positions,
        int capacity
    );

    /// <summary>返回指定版本下生物群系 ID 的显示名称。</summary>
    /// <summary>Returns the display name of a biome ID for the given version.</summary>
    string BiomeName(int version, int biome);
}
