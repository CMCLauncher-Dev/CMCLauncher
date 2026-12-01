// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 种子地图：根据世界种子离线预测生物群系分布与结构位置，渲染为位图并
// 叠加结构标记，供用户在创建世界前预览地图。实际生成由平台原生库完成
// （ISeedMapNative），本类负责参数校验、坐标换算、标记绘制与交互辅助
// （平移/缩放/命中检测）。
//
// Seed map: predicts biome distribution and structure locations offline
// from a world seed, renders them into a bitmap with structure markers,
// and lets users preview the map before creating a world. Actual
// generation is done by the platform native library (ISeedMapNative);
// this class handles parameter validation, coordinate conversion, marker
// drawing, and interaction helpers (pan/zoom/hit testing).
// ============================================================================

using System.Globalization;

namespace CMCLauncher;

/// <summary>
/// 种子地图上的一个世界坐标点（X/Z 方块坐标）。
/// </summary>
/// <summary>
/// A world coordinate point on the seed map (X/Z block coordinates).
/// </summary>
public readonly record struct SeedMapPoint(int X, int Z);

/// <summary>
/// 种子地图上预测出的一个结构位置：世界坐标 + 结构类型索引（对应 <see cref="SeedMap.StructureNames"/>）。
/// </summary>
/// <summary>
/// A predicted structure location on the seed map: world coordinates plus
/// a structure type index (corresponding to <see cref="SeedMap.StructureNames"/>).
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

/// <summary>
/// 种子地图支持的维度。数值与 Minecraft 内部维度 ID 保持一致（主世界 0、下界 -1、末地 1）。
/// </summary>
/// <summary>
/// Dimensions supported by the seed map. Values match Minecraft's internal
/// dimension IDs (Overworld 0, Nether -1, End 1).
/// </summary>
public enum SeedMapDimension
{
    Overworld,
    Nether = -1,
    End = 1,
}

/// <summary>
/// 种子地图：根据世界种子离线预测生物群系分布与结构位置，
/// 渲染为位图并叠加结构标记，供用户在创建世界前预览地图。
/// 实际生成由平台原生库完成（<see cref="ISeedMapNative"/>），本类负责参数校验、
/// 坐标换算、标记绘制与交互辅助（平移/缩放/命中检测）。
/// </summary>
/// <summary>
/// Seed map: predicts biome distribution and structure locations offline
/// from a world seed, renders them into a bitmap with structure markers,
/// and lets users preview the map before creating a world. Actual
/// generation is done by the platform native library
/// (<see cref="ISeedMapNative"/>); this class handles parameter validation,
/// coordinate conversion, marker drawing, and interaction helpers
/// (pan/zoom/hit testing).
/// </summary>
public sealed class SeedMap
{
    /// <summary>结构类型索引：显示全部结构。</summary>
    /// <summary>Structure type index: show all structures.</summary>
    public const int AllStructures = 16;
    /// <summary>默认地图采样尺寸（宽/高采样点数）。</summary>
    /// <summary>Default map sampling size (width/height in sample points).</summary>
    public const int Size = 192;
    /// <summary>高细节模式下的采样倍率（每个显示像素对应 2x2 采样）。</summary>
    /// <summary>Sampling multiplier in high-detail mode (each display pixel maps to 2x2 samples).</summary>
    public const int DisplayDetail = 2;
    /// <summary>Minecraft 世界边界（±29,999,984 方块）。</summary>
    /// <summary>Minecraft world boundary (±29,999,984 blocks).</summary>
    public const int WorldLimit = 29_999_984;
    /// <summary>最小缩放级别（每采样点 2 方块）。</summary>
    /// <summary>Minimum zoom level (2 blocks per sample point).</summary>
    public const int MinScale = 2;
    /// <summary>最大缩放级别（每采样点 32 方块）。</summary>
    /// <summary>Maximum zoom level (32 blocks per sample point).</summary>
    public const int MaxScale = 32;
    /// <summary>默认缩放级别（每采样点 16 方块）。</summary>
    /// <summary>Default zoom level (16 blocks per sample point).</summary>
    public const int DefaultScale = 16;

    /// <summary>
    /// 支持渲染的种子地图版本列表（索引即 <see cref="version"/> 参数值）。
    /// 从 1.13.2 开始，因为该版本引入了新的生物群系生成算法。
    /// </summary>
    /// <summary>
    /// List of seed map versions that support rendering (the index is the
    /// <see cref="version"/> parameter value). Starts at 1.13.2, which
    /// introduced the new biome generation algorithm.
    /// </summary>
    public static IReadOnlyList<string> Versions { get; } =
        Array.AsReadOnly(
            new[]
            {
                "1.13.2",
                "1.14.4",
                "1.15.2",
                "1.16.1",
                "1.16.5",
                "1.17.1",
                "1.18.2",
                "1.19.2",
                "1.19.4",
                "1.20.6",
                "1.21.1",
                "1.21.3",
                "1.21.4",
                "26.1",
                "26.2",
            }
        );

    /// <summary>
    /// 结构类型显示名称表（索引即结构类型 ID）。
    /// 前 17 项为主世界结构，17-19 为下界结构，20-21 为末地结构。
    /// </summary>
    /// <summary>
    /// Display names for structure types (the index is the structure type
    /// ID). The first 17 entries are Overworld structures, 17-19 are
    /// Nether structures, and 20-21 are End structures.
    /// </summary>
    public static IReadOnlyList<string> StructureNames { get; } =
        Array.AsReadOnly(
            new[]
            {
                "Hide structures",
                "Stronghold",
                "Village",
                "Pillager outpost",
                "Desert pyramid",
                "Jungle temple",
                "Swamp hut",
                "Igloo",
                "Ocean monument",
                "Woodland mansion",
                "Ancient city",
                "Shipwreck",
                "Ocean ruins",
                "Ruined portal",
                "Trail ruins",
                "Trial chambers",
                "All structures",
                "Nether fortress",
                "Bastion remnant",
                "Ruined portal",
                "End city",
                "End gateway",
            }
        );

    // 每个采样点的生物群系 ID（由原生引擎写入）
    // Biome ID for each sample point (written by the native engine)
    readonly byte[] biomes;
    // 渲染时使用的版本索引
    // Version index used for rendering
    readonly int version;
    /// <summary>渲染结果像素（BGRA 格式，长度 = RasterWidth * RasterHeight * 4）。</summary>
    /// <summary>Rendered pixels (BGRA format, length = RasterWidth * RasterHeight * 4).</summary>
    public byte[] Pixels { get; }
    /// <summary>地图宽度（采样点数）。</summary>
    /// <summary>Map width (in sample points).</summary>
    public int Width { get; }
    /// <summary>地图高度（采样点数）。</summary>
    /// <summary>Map height (in sample points).</summary>
    public int Height { get; }
    /// <summary>位图实际宽度（采样点数 × 细节倍率）。</summary>
    /// <summary>Actual bitmap width (sample points × detail multiplier).</summary>
    public int RasterWidth { get; }
    /// <summary>位图实际高度（采样点数 × 细节倍率）。</summary>
    /// <summary>Actual bitmap height (sample points × detail multiplier).</summary>
    public int RasterHeight { get; }
    /// <summary>每个采样点覆盖的方块数（= Scale / 细节倍率）。</summary>
    /// <summary>Blocks covered by each sample point (= Scale / detail multiplier).</summary>
    public int BlocksPerSample { get; }
    // 细节倍率：高细节模式下为 2，否则为 1
    // Detail multiplier: 2 in high-detail mode, otherwise 1
    readonly int detail;
    /// <summary>预测到的结构位置列表（按距中心距离升序排列）。</summary>
    /// <summary>List of predicted structure locations (sorted by ascending distance from center).</summary>
    public IReadOnlyList<SeedMapStructure> Structures { get; }
    /// <summary>地图中心的世界坐标（已钳制到世界边界内）。</summary>
    /// <summary>World coordinates of the map center (clamped inside the world boundary).</summary>
    public SeedMapPoint Center { get; }
    /// <summary>地图左上角对应的世界坐标。</summary>
    /// <summary>World coordinates of the map's top-left corner.</summary>
    public SeedMapPoint Origin { get; }
    /// <summary>当前缩放级别（每采样点覆盖的方块数）。</summary>
    /// <summary>Current zoom level (blocks covered per sample point).</summary>
    public int Scale { get; }
    /// <summary>当前渲染的维度。</summary>
    /// <summary>Dimension currently being rendered.</summary>
    public SeedMapDimension Dimension { get; }

    /// <summary>
    /// 返回指定版本和维度下所有可选的结构类型索引列表。
    /// </summary>
    /// <summary>
    /// Returns the list of all selectable structure type indices for the
    /// given version and dimension.
    /// </summary>
    public static IEnumerable<int> StructureOptions(int version, SeedMapDimension dimension) =>
        Enumerable
            .Range(0, StructureNames.Count)
            .Where(index => SupportsStructure(version, index, dimension));

    /// <summary>
    /// 判断指定版本/维度是否支持渲染给定类型的结构。
    /// 部分结构在特定版本之后才加入游戏（如试炼密室 1.21、船难 1.19 等），
    /// 下界/末地结构仅在主世界之外的维度中有效。
    /// </summary>
    /// <summary>
    /// Determines whether the given version/dimension supports rendering
    /// the given structure type. Some structures were added to the game
    /// only after specific versions (e.g. Trial chambers 1.21, Shipwreck
    /// 1.19, etc.), and Nether/End structures are only valid in
    /// dimensions other than the Overworld.
    /// </summary>
    public static bool SupportsStructure(
        int version,
        int structureIndex,
        SeedMapDimension dimension = SeedMapDimension.Overworld,
        bool highDetail = false
    )
    {
        // "隐藏结构"和"全部结构"始终可用
        // "Hide structures" and "All structures" are always available
        if (structureIndex is 0 or AllStructures)
            return true;
        return dimension switch
        {
            // 主世界结构：部分结构需要最低版本支持
            // Overworld structures: some require a minimum version
            SeedMapDimension.Overworld => structureIndex switch
            {
                3 => version >= 1, // 掠夺者前哨站（1.14.4+）/ Pillager outpost (1.14.4+)
                10 => version >= 7, // 远古城市（1.19.2+）/ Ancient city (1.19.2+)
                13 => version >= 3, // 废墟传送门（1.16.1+）/ Ruined portal (1.16.1+)
                14 => version >= 9, // 遗迹废墟（1.19.4+）/ Trail ruins (1.19.4+)
                15 => version >= 10, // 试炼密室（1.21.1+）/ Trial chambers (1.21.1+)
                >= 1 and <= 15 => true, // 其余主世界结构全版本支持 / Remaining Overworld structures supported in all versions
                _ => false,
            },
            // 下界结构：堡垒全版本，遗迹/废墟传送门 1.16.1+
            // Nether structures: fortress in all versions, bastion/ruined portal 1.16.1+
            SeedMapDimension.Nether => structureIndex == 17
                || (version >= 3 && structureIndex is 18 or 19),
            // 末地结构：末地城/末地传送门全版本
            // End structures: End city/End gateway in all versions
            SeedMapDimension.End => structureIndex is 20 or 21,
            _ => false,
        };
    }

    /// <summary>
    /// 解析世界种子：纯数字直接解析为 long；
    /// 文本种子使用 Minecraft 的字符串哈希算法（逐字符 hash = hash * 31 + c）。
    /// </summary>
    /// <summary>
    /// Parses a world seed: pure numbers are parsed directly as long;
    /// text seeds use Minecraft's string hash algorithm
    /// (per character: hash = hash * 31 + c).
    /// </summary>
    public static long ParseSeed(string seed)
    {
        var text = seed.Trim();
        if (text.Length == 0)
            throw new ArgumentException("A world seed is required.", nameof(seed));
        // 优先尝试数字种子
        // Try a numeric seed first
        if (
            long.TryParse(
                text,
                NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture,
                out var value
            )
        )
            return value;
        // 文本种子：Minecraft 使用 Java String.hashCode 算法
        // Text seed: Minecraft uses the Java String.hashCode algorithm
        var hash = 0;
        foreach (var character in text)
            hash = unchecked(hash * 31 + character);
        return hash;
    }

    /// <summary>
    /// 创建种子地图并立即渲染：校验参数 → 计算地图范围 → 调用原生引擎生成生物群系与结构 → 绘制结构标记。
    /// </summary>
    /// <summary>
    /// Creates a seed map and renders it immediately: validates parameters
    /// → computes the map range → calls the native engine to generate
    /// biomes and structures → draws structure markers.
    /// </summary>
    /// <param name="seed">世界种子（数字或文本哈希后的值）。</param>
    /// <param name="version">版本索引（<see cref="Versions"/> 中的位置）。</param>
    /// <param name="structureIndex">要渲染的结构类型索引。</param>
    /// <param name="center">期望的地图中心坐标（会被钳制到世界边界内）。</param>
    /// <param name="scale">缩放级别（每采样点覆盖的方块数，2-32）。</param>
    /// <param name="width">地图宽度（采样点数，1-640）。</param>
    /// <param name="height">地图高度（采样点数，1-512）。</param>
    /// <param name="dimension">渲染维度。</param>
    /// <param name="highDetail">是否启用高细节模式（2x 采样，需 scale 为偶数）。</param>
    /// <param name="seed">World seed (numeric, or the hashed value of text).</param>
    /// <param name="version">Version index (position in <see cref="Versions"/>).</param>
    /// <param name="structureIndex">Structure type index to render.</param>
    /// <param name="center">Desired map center coordinates (clamped inside the world boundary).</param>
    /// <param name="scale">Zoom level (blocks covered per sample point, 2-32).</param>
    /// <param name="width">Map width (sample points, 1-640).</param>
    /// <param name="height">Map height (sample points, 1-512).</param>
    /// <param name="dimension">Dimension to render.</param>
    /// <param name="highDetail">Whether to enable high-detail mode (2x sampling, requires an even scale).</param>
    public SeedMap(
        long seed,
        int version,
        int structureIndex,
        SeedMapPoint center,
        int scale,
        int width = Size,
        int height = Size,
        SeedMapDimension dimension = SeedMapDimension.Overworld,
        bool highDetail = false
    )
    {
        // ---- 参数校验 ----
        // ---- Parameter validation ----
        if (version < 0 || version >= Versions.Count)
            throw new ArgumentOutOfRangeException(nameof(version));
        if (
            structureIndex < 0
            || structureIndex >= StructureNames.Count
            || !SupportsStructure(version, structureIndex, dimension)
        )
            throw new ArgumentOutOfRangeException(nameof(structureIndex));
        if (scale < MinScale || scale > MaxScale)
            throw new ArgumentOutOfRangeException(nameof(scale));

        if (!Enum.IsDefined(typeof(SeedMapDimension), dimension))
            throw new ArgumentOutOfRangeException(nameof(dimension));
        this.version = version;
        Dimension = dimension;
        Scale = scale;
        if (width is < 1 or > 640 || height is < 1 or > 512)
            throw new ArgumentOutOfRangeException(nameof(width), "Invalid seed map dimensions.");
        Width = width;
        Height = height;
        // 高细节模式仅在 scale 为偶数时生效（保证每采样点至少 1 方块）
        // High-detail mode only takes effect when scale is even (guarantees at least 1 block per sample point)
        detail = highDetail && scale % DisplayDetail == 0 ? DisplayDetail : 1;
        RasterWidth = width * detail;
        RasterHeight = height * detail;
        BlocksPerSample = scale / detail;
        // 分配像素（BGRA）和生物群系缓冲区
        // Allocate the pixel (BGRA) and biome buffers
        biomes = new byte[RasterWidth * RasterHeight];
        Pixels = new byte[RasterWidth * RasterHeight * 4];
        // ---- 计算地图范围：中心钳制到世界边界内，保证地图不超出世界 ----
        // ---- Compute the map range: clamp the center inside the world boundary so the map never exceeds the world ----
        var radiusX = width * scale / 2;
        var radiusZ = height * scale / 2;
        Center = new(
            Math.Clamp(center.X, -WorldLimit + radiusX, WorldLimit - (width * scale - radiusX)),
            Math.Clamp(center.Z, -WorldLimit + radiusZ, WorldLimit - (height * scale - radiusZ))
        );
        Origin = new(Center.X - radiusX, Center.Z - radiusZ);
        // ---- 调用原生引擎渲染 ----
        // ---- Call the native engine to render ----
        var positions = new SeedMapStructure[4096];
        // 将 UI 结构索引转换为原生引擎内部类型 ID
        // Convert the UI structure index to the native engine's internal type ID
        var nativeType = structureIndex switch
        {
            AllStructures => -3,
            0 => -1,
            1 => -2,
            _ => structureIndex - 2,
        };
        var native = LauncherPlatform.Current.SeedMapNative
            ?? throw new PlatformNotSupportedException(
                "Seed map requires a platform native library."
            );
        var count = native.Render(
            version,
            unchecked((ulong)seed),
            Origin.X,
            Origin.Z,
            BlocksPerSample,
            RasterWidth,
            RasterHeight,
            (int)dimension,
            nativeType,
            Pixels,
            biomes,
            positions,
            positions.Length
        );
        if (count < 0)
            throw new InvalidOperationException("Biome generation failed.");

        // 结构按距中心距离升序排列，便于 UI 优先展示最近的
        // Structures are sorted by ascending distance from center so the UI can show the nearest ones first
        Structures = Array.AsReadOnly(
            positions
                .Take(count)
                .OrderBy(position => DistanceSquared(new(position.X, position.Z), Center))
                .ToArray()
        );
        // 在位图上绘制每个结构的标记图标
        // Draw each structure's marker icon on the bitmap
        foreach (var position in Structures)
            DrawMarker(position);
    }

    /// <summary>
    /// 计算平移后的新中心坐标。
    /// <paramref name="horizontal"/>/<paramref name="vertical"/> 为拖拽位移占地图宽/高的比例。
    /// </summary>
    /// <summary>
    /// Computes the new center coordinates after panning.
    /// <paramref name="horizontal"/>/<paramref name="vertical"/> are the
    /// drag displacement as a fraction of the map width/height.
    /// </summary>
    public SeedMapPoint PanBy(double horizontal, double vertical) =>
        new(
            Center.X - (int)Math.Round(horizontal * Width * Scale),
            Center.Z - (int)Math.Round(vertical * Height * Scale)
        );

    /// <summary>
    /// 计算以指定屏幕点为锚点缩放后的新中心坐标（保持锚点下的世界坐标不变）。
    /// </summary>
    /// <summary>
    /// Computes the new center coordinates after zooming anchored at the
    /// given screen point (the world coordinates under the anchor stay
    /// unchanged).
    /// </summary>
    public SeedMapPoint ZoomAt(double horizontal, double vertical, int newScale) =>
        new(
            Center.X + (int)Math.Round((horizontal - .5) * Width * (Scale - newScale)),
            Center.Z + (int)Math.Round((vertical - .5) * Height * (Scale - newScale))
        );

    /// <summary>
    /// 将屏幕相对坐标（0-1）转换为世界坐标。
    /// </summary>
    /// <summary>
    /// Converts relative screen coordinates (0-1) to world coordinates.
    /// </summary>
    public SeedMapPoint PositionAt(double x, double y) =>
        new(Origin.X + MapOffset(x, Width), Origin.Z + MapOffset(y, Height));

    /// <summary>
    /// 生成跳转到指定结构的 /execute in ... run tp 命令（Y 坐标保持当前高度）。
    /// </summary>
    /// <summary>
    /// Generates an /execute in ... run tp command to jump to the given
    /// structure (the Y coordinate keeps the current height).
    /// </summary>
    public static string TeleportCommand(SeedMapStructure structure, SeedMapDimension dimension)
    {
        var target = dimension switch
        {
            SeedMapDimension.Nether => "the_nether",
            SeedMapDimension.End => "the_end",
            _ => "overworld",
        };
        return FormattableString.Invariant(
            $"/execute in minecraft:{target} run tp @s {structure.X} ~ {structure.Z}"
        );
    }

    // 将 0-1 比例转换为地图内的方块偏移量（钳制到有效范围）
    // Converts a 0-1 fraction to a block offset within the map (clamped to the valid range)
    int MapOffset(double fraction, int samples) =>
        Math.Clamp((int)(fraction * samples * Scale), 0, samples * Scale - 1);

    /// <summary>
    /// 查询屏幕相对坐标（0-1）处的生物群系名称。
    /// </summary>
    /// <summary>
    /// Queries the biome name at the given relative screen coordinates (0-1).
    /// </summary>
    public string BiomeAt(double x, double y)
    {
        var column = Math.Clamp((int)(x * RasterWidth), 0, RasterWidth - 1);
        var row = Math.Clamp((int)(y * RasterHeight), 0, RasterHeight - 1);
        var native = LauncherPlatform.Current.SeedMapNative
            ?? throw new PlatformNotSupportedException(
                "Seed map requires a platform native library."
            );
        // 原生引擎返回的名称用下划线分隔，替换为空格以便显示
        // Names returned by the native engine are underscore-separated; replace with spaces for display
        return native.BiomeName(version, biomes[row * RasterWidth + column]).Replace('_', ' ');
    }

    /// <summary>
    /// 命中检测：返回屏幕相对坐标（0-1）附近（6 采样点半径内）最近的结构，无则返回 null。
    /// </summary>
    /// <summary>
    /// Hit testing: returns the nearest structure near the given relative
    /// screen coordinates (0-1) within a 6-sample-point radius, or null if
    /// none.
    /// </summary>
    public SeedMapStructure? StructureAt(double x, double y)
    {
        var column = x * Width;
        var row = y * Height;
        SeedMapStructure? best = null;
        // 命中半径：6 采样点（平方距离 36）
        // Hit radius: 6 sample points (squared distance 36)
        var minDistance = 36d;
        foreach (var position in Structures)
        {
            // 将结构世界坐标转换为采样点坐标后计算距离
            // Convert the structure's world coordinates to sample point coordinates, then compute the distance
            var dx = (position.X - Origin.X) / (double)Scale - column;
            var dy = (position.Z - Origin.Z) / (double)Scale - row;
            var distance = dx * dx + dy * dy;
            if (distance <= minDistance)
            {
                best = position;
                minDistance = distance;
            }
        }
        return best;
    }

    // 5x5 像素字形，绘制在深色徽章上以保证在明亮生物群系上的可读性。
    // 键为原生引擎返回的结构类型 ID，值为字形位图（'1' 为前景像素）和颜色。
    // 5x5 pixel glyphs, drawn on a dark badge to guarantee readability over bright biomes.
    // The key is the structure type ID returned by the native engine; the value is the glyph bitmap ('1' = foreground pixel) and color.
    static readonly (string Glyph, int Color)[] markerStyles =
    [
        ("", 0), // hidden
        ("1111101010011100101011111", 0xeab5ff),
        ("0010001110111111010111111", 0xffc66e),
        ("0111001010111110010001110", 0xff998f),
        ("0010001110011101111111011", 0xffd96a),
        ("0010001110001000111011111", 0x93e889),
        ("0001100111011101110001100", 0x9ceea3),
        ("0000001110111111101111111", 0xd9fbff),
        ("0010010101111110111000100", 0x86ffff),
        ("1010111111101011111111011", 0xeda572),
        ("0111010001101011000101110", 0x97cdfd),
        ("0010000110001111111101110", 0x7ce2ff),
        ("0000010100111011011111111", 0x9bc9fc),
        ("0111011011100011101101110", 0xef9aff),
        ("1100001100001100110011000", 0xf3a95d),
        ("1000101010001000101010001", 0x8bf6cf),
        ("", 0), // all
        ("1010111111011100111011111", 0xff8079),
        ("1110010111111011010111111", 0xf5c171),
        ("0111011011100011101101110", 0xf295ff),
        ("0111000100011100010011111", 0xf7ec9a),
        ("0010001010101010101000100", 0xd4abff),
    ];

    // 在位图上绘制一个结构标记：深色菱形徽章 + 5x5 字形图标 + 浅色描边
    // Draws a structure marker on the bitmap: dark diamond badge + 5x5 glyph icon + light outline
    void DrawMarker(SeedMapStructure position)
    {
        // 结构世界坐标 → 位图像素坐标
        // Structure world coordinates → bitmap pixel coordinates
        var x = (position.X - Origin.X) / BlocksPerSample;
        var z = (position.Z - Origin.Z) / BlocksPerSample;
        var radius = 4 * detail;
        var (glyph, color) = markerStyles[position.Type];
        // 遍历标记覆盖的像素范围（裁剪到位图边界内）
        // Iterate over the pixel range covered by the marker (clipped to the bitmap bounds)
        for (
            var row = Math.Max(0, z - radius);
            row <= Math.Min(RasterHeight - 1, z + radius);
            row++
        )
        for (
            var column = Math.Max(0, x - radius);
            column <= Math.Min(RasterWidth - 1, x + radius);
            column++
        )
        {
            // 相对于标记中心的偏移（以显示像素为单位）
            // Offset relative to the marker center (in display pixels)
            var dx = (column - x) / (double)detail;
            var dz = (row - z) / (double)detail;
            // 菱形范围：曼哈顿距离 > 6 的像素不绘制
            // Diamond range: pixels with Manhattan distance > 6 are not drawn
            if (Math.Abs(dx) + Math.Abs(dz) > 6)
                continue;
            var pixel = (row * RasterWidth + column) * 4;
            // 将偏移映射到 5x5 字形坐标
            // Map the offset to 5x5 glyph coordinates
            var glyphX = (int)Math.Floor(dx + 2.5);
            var glyphZ = (int)Math.Floor(dz + 2.5);
            var icon =
                glyphX is >= 0 and < 5
                && glyphZ is >= 0 and < 5
                && glyph[glyphZ * 5 + glyphX] == '1';
            // 颜色优先级：字形前景色 > 浅色描边（半径 4 以外）> 深色徽章底色
            // Color priority: glyph foreground > light outline (beyond radius 4) > dark badge base
            var rgb =
                icon ? color
                : dx * dx + dz * dz >= 16 ? 0xeeeeee
                : 0x20232c;
            Pixels[pixel] = (byte)rgb;
            Pixels[pixel + 1] = (byte)(rgb >> 8);
            Pixels[pixel + 2] = (byte)(rgb >> 16);
        }
    }

    // 两点间的平方欧氏距离（避免开方，仅用于排序比较）
    // Squared Euclidean distance between two points (avoids the square root; used only for sort comparisons)
    static long DistanceSquared(SeedMapPoint a, SeedMapPoint b)
    {
        var x = (long)a.X - b.X;
        var z = (long)a.Z - b.Z;
        return x * x + z * z;
    }
}
