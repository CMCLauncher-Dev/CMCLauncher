// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 插件协议数据模型：定义插件索引/目录/清单/发布/包等 JSON 协议记录
// （PluginSummary、PluginIndex、PluginDetails、PluginRelease、PluginPackage、
// PluginManifest 等），以及 SemVer 版本解析与比较（SemVersion）和
// 运行环境兼容性判断（PluginEnvironment）。
//
// Plugin protocol data models: defines the JSON protocol records for the
// plugin index/catalog/manifest/release/package (PluginSummary,
// PluginIndex, PluginDetails, PluginRelease, PluginPackage, PluginManifest,
// etc.), plus SemVer version parsing and comparison (SemVersion) and
// runtime environment compatibility checks (PluginEnvironment).
// ============================================================================

using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Text.Json.Serialization;

namespace CMCLauncher.Plugins;

// 插件摘要：索引中的插件条目。
// Plugin summary: a plugin entry in the index.
public record PluginSummary(string Id, string Name, string Author, string Description,
    string Category, string Icon, string Metadata, bool Deprecated);
// 插件索引：包含模式版本、更新时间与插件摘要数组。
// Plugin index: contains the schema version, update time, and the array
// of plugin summaries.
public record PluginIndex(int SchemaVersion, [property: JsonRequired] DateTimeOffset UpdatedAt, PluginSummary[] Plugins);
// 直连索引（direct index）：用于直接下载渠道的索引格式。
// Direct index: the index format used by the direct-download channel.
internal record DirectIndex(int SchemaVersion, DirectIndexEntry[] Plugins);
// 直连索引条目：包含本地化与 Logo 信息。
// Direct index entry: contains localization and logo information.
internal record DirectIndexEntry(string Id, string Name, string Category, string Description, string Version, string Metadata)
{
    public bool Delisted { get; init; }
    // 本地化翻译（按语言代码索引）。
    // Localized translations (keyed by language code).
    public Dictionary<string, PluginTranslation>? Localizations { get; init; }
    // 插件 Logo。/ The plugin logo.
    public PluginLogo? Logo { get; init; }
}
// 插件 Logo：类型（字形/字体/图片路径）。
// Plugin logo: kind (glyph/font/image path).
public record PluginLogo(string Kind, string? Glyph, string? FontFamily, string? Path);
// 插件翻译：名称与描述。
// Plugin translation: name and description.
public record PluginTranslation(string? Name, string? Description)
{
    // 按语言代码查找翻译（忽略大小写，下划线转连字符）。
    // Finds a translation by language code (case-insensitive, underscore
    // converted to hyphen).
    public static PluginTranslation? Find(Dictionary<string, PluginTranslation>? values, string? locale) =>
        values?.FirstOrDefault(pair => pair.Key.Equals(locale?.Replace('_', '-'), StringComparison.OrdinalIgnoreCase)).Value;
}
// 直连下载信息：类型、路径、SHA-256 与大小。
// Direct download info: kind, path, SHA-256, and size.
public record DirectDownload(string Kind, string Path, string Sha256, long Size);
// 直连插件信息：在 PluginManifest 基础上附加渠道、更新日志、
// 许可证文件与下载信息。
// Direct plugin info: extends PluginManifest with channel, changelog,
// license file, and download information.
public record DirectPluginInfo : PluginManifest
{
    public bool Delisted { get; init; }
    public DirectPluginInfo(int schemaVersion, string id, string name, string author, string description, string category,
        string version, string apiVersion, string minLauncherVersion, string? maxLauncherVersion, bool preview, string icon,
        string license, PluginEntry[] entryPoints, PluginDependency[] dependencies)
        : base(schemaVersion, id, name, author, description, category, version, apiVersion, minLauncherVersion,
            maxLauncherVersion, preview, icon, license, entryPoints, dependencies) { }
    // 发布渠道。/ The release channel.
    [JsonRequired] public string Channel { get; init; } = null!;
    // 更新日志。/ The changelog.
    [JsonRequired] public string Changelog { get; init; } = null!;
    // 许可证文件。/ The license file.
    [JsonRequired] public string LicenseFile { get; init; } = null!;
    // 下载信息。/ The download information.
    [JsonRequired] public DirectDownload Download { get; init; } = null!;
    // 插件 Logo。/ The plugin logo.
    public PluginLogo? Logo { get; init; }
}
// 插件详情：目录中的完整插件信息，包含各渠道最新版本与全部发布版本。
// Plugin details: the full plugin information in the catalog, including
// the latest version per channel and all release versions.
public record PluginDetails(int SchemaVersion, string Id, string Name, string Author, string Description,
    string Category, string Icon, string License, bool Deprecated, [property: JsonRequired] bool Delisted,
    Dictionary<string, string?> Latest, PluginRelease[] Versions)
{
    // 本地化翻译（按语言代码索引）。
    // Localized translations (keyed by language code).
    public Dictionary<string, PluginTranslation>? Localizations { get; init; }
    // 插件 Logo。/ The plugin logo.
    public PluginLogo? Logo { get; init; }
    // 认证标识只由宿主计算，外部 JSON 无权指定此值。
    // Only the host computes this badge. External JSON cannot supply it.
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsOfficial { get; internal init; }
    // Logo 图片 URI。/ The logo image URI.
    public Uri? LogoUri { get; init; }
    // 获取本地化名称（无翻译时回退到默认名称）。
    // Gets the localized name (falls back to the default name when no
    // translation exists).
    public string NameFor(string? locale) => PluginTranslation.Find(Localizations, locale)?.Name ?? Name;
    // 获取本地化描述（无翻译时回退到默认描述）。
    // Gets the localized description (falls back to the default
    // description when no translation exists).
    public string DescriptionFor(string? locale) => PluginTranslation.Find(Localizations, locale)?.Description ?? Description;
}
// 插件依赖：依赖的插件 ID 与版本范围。
// Plugin dependency: the depended plugin ID and version range.
public record PluginDependency(string Id, string MinVersion, string? MaxVersion);
// 插件包：特定 UI 框架/平台/架构的下载包。
// Plugin package: a download package for a specific UI framework/
// platform/architecture.
public record PluginPackage(string UiFramework, string[] Platforms, string[] Architectures,
    Uri Url, string Sha256, long Size)
{
    // 直连插件信息（直连渠道）。/ Direct plugin info (direct channel).
    public DirectPluginInfo? DirectInfo { get; init; }
    // 仅官方聚合目录中的匹配条目提供此附加摘要，安装时仍需核对 info.json 中的 SHA-256。
    // Only matching official catalog entries supply this additional digest. Installation still checks SHA-256 from info.json.
    internal string? OfficialSha512 { get; init; }
    // 安装目录名。/ The install directory name.
    public string? DirectoryName { get; init; }
}
// 插件发布版本：版本、API 版本、启动器版本范围、渠道、
// 包与依赖等。
// Plugin release: version, API version, launcher version range, channel,
// packages, and dependencies.
public record PluginRelease(string Version, string ApiVersion, string MinLauncherVersion,
    string? MaxLauncherVersion, [property: JsonRequired] bool Preview, string Channel, DateTimeOffset PublishedAt,
    bool Deprecated, [property: JsonRequired] bool Blocked, string? BlockReason, string Changelog,
    PluginPackage[] Packages, PluginDependency[] Dependencies);
// 插件入口点：特定 UI 框架/平台/架构的程序集与类型。
// Plugin entry point: the assembly and type for a specific UI framework/
// platform/architecture.
public record PluginEntry(string UiFramework, string[] Platforms, string[] Architectures,
    string Assembly, string Type);
// 插件清单：插件包内的 manifest.json 内容。
// Plugin manifest: the contents of manifest.json inside a plugin package.
public record PluginManifest(int SchemaVersion, string Id, string Name, string Author, string Description,
    string Category, string Version, string ApiVersion, string MinLauncherVersion,
    string? MaxLauncherVersion, [property: JsonRequired] bool Preview, string Icon, string License,
    PluginEntry[] EntryPoints, PluginDependency[] Dependencies)
{
    // 本地化翻译（按语言代码索引）。
    // Localized translations (keyed by language code).
    public Dictionary<string, PluginTranslation>? Localizations { get; init; }
    // 获取本地化名称（无翻译时回退到默认名称）。
    // Gets the localized name (falls back to the default name when no
    // translation exists).
    public string NameFor(string? locale) => PluginTranslation.Find(Localizations, locale)?.Name ?? Name;
    // 获取本地化描述（无翻译时回退到默认描述）。
    // Gets the localized description (falls back to the default
    // description when no translation exists).
    public string DescriptionFor(string? locale) => PluginTranslation.Find(Localizations, locale)?.Description ?? Description;
}

// SemVer 版本解析与比较：严格遵循语义化版本规范
// （核心版本 + 可选预发布段 + 可选构建元数据）。
// SemVer version parsing and comparison: strictly follows the semantic
// versioning specification (core version + optional prerelease segment +
// optional build metadata).
public sealed class SemVersion : IComparable<SemVersion>
{
    // SemVer 正则：核心版本三段 + 可选预发布段 + 可选构建元数据。
    // SemVer regex: three core segments + optional prerelease segment +
    // optional build metadata.
    private static readonly Regex Pattern = new(
        @"\A(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?\z",
        RegexOptions.CultureInvariant);
    // 核心版本三段（major/minor/patch）。
    // The three core segments (major/minor/patch).
    private readonly string[] core;
    // 预发布段（无则为空数组）。/ The prerelease segments (empty array if none).
    private readonly string[] pre;
    // 是否为预发布版本。/ Whether this is a prerelease version.
    public bool IsPrerelease => pre.Length > 0;

    // 解析 SemVer 字符串；格式非法（含预发布数字段前导零）时抛出 FormatException。
    // Parses a SemVer string; throws FormatException when the format is
    // invalid (including leading zeros in numeric prerelease segments).
    public SemVersion(string value)
    {
        var match = Pattern.Match(value);
        if (!match.Success)
            throw new FormatException($"Invalid SemVer: {value}");
        core = new[] { match.Groups[1].Value, match.Groups[2].Value, match.Groups[3].Value };
        pre = match.Groups[4].Success ? match.Groups[4].Value.Split('.') : Array.Empty<string>();
        if (pre.Any(part => Numeric(part) && part.Length > 1 && part[0] == '0'))
            throw new FormatException($"Invalid SemVer: {value}");
    }

    // 判断字符串是否全为数字。/ Checks whether the string is all digits.
    private static bool Numeric(string value) => value.All(c => c is >= '0' and <= '9');

    // 数字段比较：先按长度（位数），再按字典序。
    // Numeric segment comparison: by length (digit count) first, then
    // lexicographically.
    private static int CompareNumber(string left, string right) =>
        left.Length == right.Length ? string.CompareOrdinal(left, right) : left.Length.CompareTo(right.Length);

    // 按 SemVer 规范比较版本：核心版本 → 预发布（预发布 < 正式版）→
    // 预发布段逐段比较（数字段 < 字母段）。
    // Compares versions per the SemVer spec: core version → prerelease
    // (prerelease < release) → prerelease segments compared one by one
    // (numeric segment < alphanumeric segment).
    public int CompareTo(SemVersion? other)
    {
        if (other is null)
            return 1;
        for (var i = 0; i < core.Length; i++)
        {
            var result = CompareNumber(core[i], other.core[i]);
            if (result != 0)
                return result;
        }
        if (IsPrerelease != other.IsPrerelease)
            return IsPrerelease ? -1 : 1;
        for (var i = 0; i < Math.Min(pre.Length, other.pre.Length); i++)
        {
            var leftNumeric = Numeric(pre[i]);
            var rightNumeric = Numeric(other.pre[i]);
            var result = leftNumeric == rightNumeric
                ? leftNumeric ? CompareNumber(pre[i], other.pre[i]) : string.CompareOrdinal(pre[i], other.pre[i])
                : leftNumeric ? -1 : 1;
            if (result != 0)
                return result;
        }
        return pre.Length.CompareTo(other.pre.Length);
    }
}

// 插件运行环境：当前 UI 框架、平台、架构与启动器版本，
// 用于判断插件兼容性。
// Plugin runtime environment: the current UI framework, platform,
// architecture, and launcher version, used to determine plugin
// compatibility.
public record PluginEnvironment(string Framework, string Platform, string Architecture, string LauncherVersion)
{
    // 当前支持的插件 API 版本。/ The currently supported plugin API version.
    public const string ApiVersion = "0.1";

    // 创建当前运行环境。/ Creates the current runtime environment.
    public static PluginEnvironment Current(string framework) => new(framework,
        OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsLinux() ? "linux" :
        OperatingSystem.IsMacOS() ? "macos" : "unsupported",
        RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant(),
        LauncherUpdates.CurrentVersion);

    // 判断当前环境是否匹配给定的 UI 框架/平台/架构集合。
    // Checks whether the current environment matches the given UI
    // framework/platform/architecture sets.
    public bool Matches(string framework, string[] platforms, string[] architectures) =>
        Framework == framework && platforms.Contains(Platform) && architectures.Contains(Architecture);

    // 判断当前启动器版本与 API 版本是否满足要求。
    // Checks whether the current launcher version and API version meet
    // the requirements.
    public bool Supports(string api, string minimum, string? maximum)
    {
        var current = new SemVersion(LauncherVersion);
        // 同时支持页面插件 API 0.1 和桌面工具 API 0.2，两者都受启动器版本范围限制。
        // Support page API 0.1 and desktop tool API 0.2 within the declared launcher version range.
        return (api == ApiVersion || api == "0.2") && current.CompareTo(new(minimum)) >= 0
            && (maximum is null || current.CompareTo(new(maximum)) <= 0);
    }

    // 返回发布版本的不兼容原因（null 表示兼容）：
    // 被阻止、预览无适配器、API/版本不兼容、平台/架构不匹配。
    // Returns the incompatibility reason for a release (null means
    // compatible): blocked, preview without adapter, API/version
    // incompatible, or platform/architecture mismatch.
    public string? Incompatibility(PluginRelease release)
    {
        if (release.Blocked)
            return release.BlockReason ?? "Blocked plugin version";
        if (release.Preview && !release.Packages.Any(package => package.DirectInfo is not null))
            return "Repository preview requires a supported preview adapter";
        if (!Supports(release.ApiVersion, release.MinLauncherVersion, release.MaxLauncherVersion))
            return "Incompatible launcher or Plugin API version";
        if (!release.Packages.Any(p => Matches(p.UiFramework, p.Platforms, p.Architectures)))
            return "Incompatible operating system, CPU or UI framework";
        return null;
    }

    // 按渠道选择最佳发布版本：排除已下架/弃用/不兼容的版本，
    // stable 渠道排除预发布版本，取最高版本。
    // Selects the best release for a channel: excludes delisted/
    // deprecated/incompatible versions, excludes prerelease versions on
    // the stable channel, and picks the highest version.
    public PluginRelease? Select(PluginDetails details, string channel) =>
        details.Delisted ? null : details.Versions
            .Where(r => (channel == "all" || r.Channel == channel) && !r.Deprecated && Incompatibility(r) is null)
            .Where(r => channel != "stable" || !new SemVersion(r.Version).IsPrerelease)
            .OrderByDescending(r => new SemVersion(r.Version)).FirstOrDefault();
}
