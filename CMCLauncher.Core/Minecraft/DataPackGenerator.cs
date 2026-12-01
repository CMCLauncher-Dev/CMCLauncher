// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 数据包生成器（partial）：本部分负责版本格式映射与选项校验；
// 目录创建与条目写入逻辑在 DataPackProject.cs 中。
//
// Data pack generator (partial): this part handles version format mapping
// and option validation; directory creation and entry writing logic live
// in DataPackProject.cs.
// ============================================================================

using System.Text;

namespace CMCLauncher.Core.Minecraft.DataPacks;

// 数据包生成器（partial）：本部分负责版本格式映射与选项校验；
// 目录创建与条目写入逻辑在 DataPackProject.cs 中。
// Data pack generator (partial): this part handles version format mapping
// and option validation; directory creation and entry writing logic live
// in DataPackProject.cs.
public static partial class DataPackGenerator
{
    // 数据包格式独立于资源包格式；只匹配明确列出的正式版，不猜测快照或未来版本。
    // Data pack formats are independent of resource pack formats; only
    // explicitly listed release versions are matched, never guessing
    // snapshots or future versions.
    static readonly IReadOnlyDictionary<string, (int Major, int Minor)> Formats = BuildFormats();

    // 所有受支持的 Minecraft 正式版列表（即 Formats 的键）。
    // All supported Minecraft release versions (i.e. the keys of Formats).
    public static IReadOnlyList<string> SupportedGameVersions { get; } =
        Array.AsReadOnly(Formats.Keys.ToArray());

    // 构建版本 → 数据包格式（major, minor）映射表。
    // Builds the version → data pack format (major, minor) mapping table.
    static IReadOnlyDictionary<string, (int Major, int Minor)> BuildFormats()
    {
        var result = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
        void Add(int major, params string[] versions)
        {
            foreach (var version in versions)
                result.Add(version, (major, 0));
        }
        Add(4, "1.13", "1.13.1", "1.13.2", "1.14", "1.14.1", "1.14.2", "1.14.3", "1.14.4");
        Add(5, "1.15", "1.15.1", "1.15.2", "1.16", "1.16.1");
        Add(6, "1.16.2", "1.16.3", "1.16.4", "1.16.5");
        Add(7, "1.17", "1.17.1");
        Add(8, "1.18", "1.18.1");
        Add(9, "1.18.2");
        Add(10, "1.19", "1.19.1", "1.19.2");
        Add(12, "1.19.3");
        Add(13, "1.19.4");
        Add(15, "1.20", "1.20.1");
        Add(18, "1.20.2");
        Add(26, "1.20.3", "1.20.4");
        Add(41, "1.20.5", "1.20.6");
        Add(48, "1.21", "1.21.1");
        Add(57, "1.21.2", "1.21.3");
        Add(61, "1.21.4");
        Add(71, "1.21.5");
        Add(80, "1.21.6");
        Add(81, "1.21.7", "1.21.8");
        Add(88, "1.21.9", "1.21.10");
        result.Add("1.21.11", (94, 1));
        result.Add("26.1", (101, 1));
        return result;
    }

    // 查询指定游戏版本对应的数据包 pack_format；不支持的版本抛出异常。
    // Queries the data pack pack_format for the given game version;
    // throws for unsupported versions.
    public static (int Major, int Minor) GetDataPackFormat(string gameVersion)
    {
        ArgumentNullException.ThrowIfNull(gameVersion);
        if (string.IsNullOrWhiteSpace(gameVersion))
            throw new ArgumentException("Value cannot be empty or whitespace.", nameof(gameVersion));
        return Formats.TryGetValue(gameVersion, out var format)
            ? format
            : throw new ArgumentException(
                "Unsupported Minecraft data pack version: " + gameVersion,
                nameof(gameVersion)
            );
    }

    /// <summary>
    /// 按所选 Minecraft 正式版生成数据包元数据，成功后返回目录。
    /// </summary>
    /// <summary>
    /// Generates data pack metadata for the selected Minecraft release
    /// version, returning the directory on success.
    /// </summary>
    public static string CreateDataPack(
        string parentDirectory,
        string packName,
        string gameVersion,
        string description = "",
        string packNamespace = "minecraft",
        CancellationToken cancellationToken = default
    ) =>
        CreateDataPack(
            parentDirectory,
            new DataPackOptions(packName, gameVersion, description, packNamespace),
            cancellationToken
        );

    // 校验数据包选项：版本受支持、名称/命名空间合法且不含保留目录名。
    // Validates data pack options: the version is supported, the name/
    // namespace is legal, and no reserved directory names are used.
    static void Validate(DataPackOptions options)
    {
        var (packName, gameVersion, description, packNamespace) = options;
        GetDataPackFormat(gameVersion);
        ArgumentNullException.ThrowIfNull(packName);
        if (string.IsNullOrWhiteSpace(packName))
            throw new ArgumentException("Value cannot be empty or whitespace.", nameof(packName));
        ArgumentNullException.ThrowIfNull(description);
        ArgumentNullException.ThrowIfNull(packNamespace);
        if (string.IsNullOrWhiteSpace(packNamespace))
            throw new ArgumentException("Value cannot be empty or whitespace.", nameof(packNamespace));
        // 使用各平台都能保存的单个目录名，不把用户输入当作相对路径。
        // Uses a single directory name that can be saved on all platforms;
        // user input is not treated as a relative path.
        if (
            Encoding.UTF8.GetByteCount(packName) > 255
            || packName is "." or ".."
            || packName.EndsWith('.')
            || packName.EndsWith(' ')
            || packName.Any(c => c < 32 || "<>:\"/\\|?*".Contains(c))
        )
            throw new ArgumentException("Invalid data pack directory name.", nameof(packName));
        if (IsReservedDirectoryName(packName))
            throw new ArgumentException("Reserved directory name.", nameof(packName));
        if (
            packNamespace.Any(c =>
                !(c is >= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '-' or '.')
            ) || packNamespace is "." or ".."
        )
            throw new ArgumentException("Invalid data pack namespace.", nameof(packNamespace));
        if (packNamespace.Length > 255 || IsReservedDirectoryName(packNamespace))
            throw new ArgumentException(
                "Invalid data pack namespace directory.",
                nameof(packNamespace)
            );
    }

    // 判断是否为 Windows 保留设备名（con/prn/aux/nul/com1-9/lpt1-9 等）。
    // Determines whether the value is a Windows reserved device name
    // (con/prn/aux/nul/com1-9/lpt1-9, etc.).
    static bool IsReservedDirectoryName(string value)
    {
        var name = value.Split('.')[0].TrimEnd(' ');
        return new[] { "con", "prn", "aux", "nul", "conin$", "conout$" }.Contains(
                name,
                StringComparer.OrdinalIgnoreCase
            )
            || name.Length == 4
                && (
                    name.StartsWith("com", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("lpt", StringComparison.OrdinalIgnoreCase)
                )
                && (name[3] is >= '1' and <= '9' or '¹' or '²' or '³');
    }
}
