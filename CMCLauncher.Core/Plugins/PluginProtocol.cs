using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Text.Json.Serialization;

namespace CMCLauncher.Plugins;

public record PluginSummary(string Id, string Name, string Author, string Description,
    string Category, string Icon, string Metadata, bool Deprecated);
public record PluginIndex(int SchemaVersion, [property: JsonRequired] DateTimeOffset UpdatedAt, PluginSummary[] Plugins);
internal record DirectIndex(int SchemaVersion, DirectIndexEntry[] Plugins);
internal record DirectIndexEntry(string Id, string Name, string Category, string Description, string Version, string Metadata)
{
    public Dictionary<string, PluginTranslation>? Localizations { get; init; }
    public PluginLogo? Logo { get; init; }
}
public record PluginLogo(string Kind, string? Glyph, string? FontFamily, string? Path);
public record PluginTranslation(string? Name, string? Description)
{
    public static PluginTranslation? Find(Dictionary<string, PluginTranslation>? values, string? locale) =>
        values?.FirstOrDefault(pair => pair.Key.Equals(locale?.Replace('_', '-'), StringComparison.OrdinalIgnoreCase)).Value;
}
public record DirectDownload(string Kind, string Path, string Sha256, long Size);
public record DirectPluginInfo : PluginManifest
{
    public DirectPluginInfo(int schemaVersion, string id, string name, string author, string description, string category,
        string version, string apiVersion, string minLauncherVersion, string? maxLauncherVersion, bool preview, string icon,
        string license, PluginEntry[] entryPoints, PluginDependency[] dependencies)
        : base(schemaVersion, id, name, author, description, category, version, apiVersion, minLauncherVersion,
            maxLauncherVersion, preview, icon, license, entryPoints, dependencies) { }
    [JsonRequired] public string Channel { get; init; } = null!;
    [JsonRequired] public string Changelog { get; init; } = null!;
    [JsonRequired] public string LicenseFile { get; init; } = null!;
    [JsonRequired] public DirectDownload Download { get; init; } = null!;
    public PluginLogo? Logo { get; init; }
}
public record PluginDetails(int SchemaVersion, string Id, string Name, string Author, string Description,
    string Category, string Icon, string License, bool Deprecated, [property: JsonRequired] bool Delisted,
    Dictionary<string, string?> Latest, PluginRelease[] Versions)
{
    public Dictionary<string, PluginTranslation>? Localizations { get; init; }
    public PluginLogo? Logo { get; init; }
    public Uri? LogoUri { get; init; }
    public string NameFor(string? locale) => PluginTranslation.Find(Localizations, locale)?.Name ?? Name;
    public string DescriptionFor(string? locale) => PluginTranslation.Find(Localizations, locale)?.Description ?? Description;
}
public record PluginDependency(string Id, string MinVersion, string? MaxVersion);
public record PluginPackage(string UiFramework, string[] Platforms, string[] Architectures,
    Uri Url, string Sha256, long Size)
{
    public PluginPackageSignature? Signature { get; init; }
    public DirectPluginInfo? DirectInfo { get; init; }
    public string? DirectoryName { get; init; }
}
public record PluginPackageSignature(Uri Url, string KeyId);
public record PluginRelease(string Version, string ApiVersion, string MinLauncherVersion,
    string? MaxLauncherVersion, [property: JsonRequired] bool Preview, string Channel, DateTimeOffset PublishedAt,
    bool Deprecated, [property: JsonRequired] bool Blocked, string? BlockReason, string Changelog,
    PluginPackage[] Packages, PluginDependency[] Dependencies);
public record PluginEntry(string UiFramework, string[] Platforms, string[] Architectures,
    string Assembly, string Type);
public record PluginManifest(int SchemaVersion, string Id, string Name, string Author, string Description,
    string Category, string Version, string ApiVersion, string MinLauncherVersion,
    string? MaxLauncherVersion, [property: JsonRequired] bool Preview, string Icon, string License,
    PluginEntry[] EntryPoints, PluginDependency[] Dependencies)
{
    public Dictionary<string, PluginTranslation>? Localizations { get; init; }
    public string NameFor(string? locale) => PluginTranslation.Find(Localizations, locale)?.Name ?? Name;
    public string DescriptionFor(string? locale) => PluginTranslation.Find(Localizations, locale)?.Description ?? Description;
}

public sealed class SemVersion : IComparable<SemVersion>
{
    private static readonly Regex Pattern = new(
        @"\A(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?\z",
        RegexOptions.CultureInvariant);
    private readonly string[] core;
    private readonly string[] pre;
    public bool IsPrerelease => pre.Length > 0;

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

    private static bool Numeric(string value) => value.All(c => c is >= '0' and <= '9');

    private static int CompareNumber(string left, string right) =>
        left.Length == right.Length ? string.CompareOrdinal(left, right) : left.Length.CompareTo(right.Length);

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

public record PluginEnvironment(string Framework, string Platform, string Architecture, string LauncherVersion)
{
    public const string ApiVersion = "0.1";

    public static PluginEnvironment Current(string framework) => new(framework,
        OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsLinux() ? "linux" :
        OperatingSystem.IsMacOS() ? "macos" : "unsupported",
        RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant(),
        LauncherUpdates.CurrentVersion);

    public bool Matches(string framework, string[] platforms, string[] architectures) =>
        Framework == framework && platforms.Contains(Platform) && architectures.Contains(Architecture);

    public bool Supports(string api, string minimum, string? maximum)
    {
        var current = new SemVersion(LauncherVersion);
        return api == ApiVersion && current.CompareTo(new(minimum)) >= 0
            && (maximum is null || current.CompareTo(new(maximum)) <= 0);
    }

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

    public PluginRelease? Select(PluginDetails details, string channel) =>
        details.Delisted ? null : details.Versions
            .Where(r => (channel == "all" || r.Channel == channel) && !r.Deprecated && Incompatibility(r) is null)
            .Where(r => channel != "stable" || !new SemVersion(r.Version).IsPrerelease)
            .OrderByDescending(r => new SemVersion(r.Version)).FirstOrDefault();
}
