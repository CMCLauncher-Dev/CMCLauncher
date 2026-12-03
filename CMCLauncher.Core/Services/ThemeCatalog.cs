// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主题目录：管理主题预设与主题定义，用于界面主题切换。
//
// Theme  catalog:  manages  theme  presets  and  theme  definitions,  used 
// for  UI  theme  switching.
// ============================================================================

using System.Text.Json;
using System.Text.RegularExpressions;

namespace CMCLauncher;

// Theme preset: ID, display name, and whether it is built in.
// 主题预设：ID、显示名称、是否内置。
public sealed record ThemePreset(string Id, string DisplayName, bool IsBuiltIn);

// Theme catalog: loads external palettes independently; a corrupted file never affects the available built-in themes.
// 主题目录：独立加载外部调色板，损坏的文件不会影响可用的内置主题。
public sealed class ThemeCatalog
{
    // A single theme definition: version, ID, display name, and base/light/dark color token sets.
    // 单个主题定义：版本、ID、显示名称，以及基础/浅色/深色三组颜色令牌。
    sealed class Definition
    {
        public int Version { get; set; } = 1;
        public string Id { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public Dictionary<string, string> Colors { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> Light { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> Dark { get; set; } = new(StringComparer.Ordinal);
    }

    const string ResourcePrefix = "CMCLauncher.Themes.";
    readonly string directory;
    readonly string? packagedDirectory;
    readonly Action<string>? diagnostic;
    // All theme definitions (built-in + external), indexed by ID.
    // 全部主题定义（内置 + 外部），按 ID 索引。
    Dictionary<string, Definition> definitions = new(StringComparer.Ordinal);
    // Set of theme IDs embedded in the assembly.
    // 程序集内嵌的主题 ID 集合。
    HashSet<string> embeddedIds = new(StringComparer.Ordinal);
    // Set of shipped (Default/) theme IDs.
    // 自带（Default/）主题 ID 集合。
    HashSet<string> builtIns = new(StringComparer.Ordinal);
    static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    // Initializes the theme catalog: removes stale copies and loads all themes.
    // 初始化主题目录：清理过期副本并加载全部主题。
    public ThemeCatalog(
        string directory,
        Action<string>? diagnostic = null,
        string? packagedDirectory = null
    )
    {
        this.directory = directory;
        this.diagnostic = diagnostic;
        this.packagedDirectory = packagedDirectory;
        BundledResources.RemoveStaleCopies(directory, "Themes", diagnostic);
        Reload();
    }

    // Assembly-embedded themes come first, then shipped themes from Default/, then user-added themes.
    // 程序集内置的主题在前，其次是 Default/ 中的自带主题，最后是用户新增的主题。
    public IReadOnlyList<ThemePreset> Presets =>
        definitions
            .Values.OrderBy(p =>
                p.Id == "craft" ? 0
                : embeddedIds.Contains(p.Id) ? 1
                : builtIns.Contains(p.Id) ? 2
                : 3
            )
            .ThenBy(p => p.Id, StringComparer.Ordinal)
            .Select(p => new ThemePreset(p.Id, p.DisplayName, builtIns.Contains(p.Id)))
            .ToArray();

    public bool IsBuiltIn(string id) => builtIns.Contains(id);

    // Reloads all themes: reads assembly-embedded themes first, then layers Default/ and user theme files on top.
    // 重新加载全部主题：先读程序集内嵌主题，再叠加 Default/ 与用户主题文件。
    public void Reload()
    {
        var next = new Dictionary<string, Definition>(StringComparer.Ordinal);
        var embedded = new HashSet<string>(StringComparer.Ordinal);
        var assembly = typeof(ThemeCatalog).Assembly;
        foreach (
            var resource in assembly
                .GetManifestResourceNames()
                .Where(n =>
                    n.StartsWith(ResourcePrefix, StringComparison.Ordinal)
                    && n.EndsWith(".json", StringComparison.Ordinal)
                )
        )
        {
            using var stream = assembly.GetManifestResourceStream(resource)!;
            var definition = Parse(new StreamReader(stream).ReadToEnd());
            next.Add(definition.Id, definition);
            embedded.Add(definition.Id);
        }
        var shipped = new HashSet<string>(embedded, StringComparer.Ordinal);
        try
        {
            // Layers external theme files: validates size, requires the ID to match the filename, and merges/overrides colors for duplicate IDs.
            // 叠加外部主题文件：校验大小、ID 与文件名一致，同 ID 时合并覆盖颜色。
            var files = BundledResources.JsonFiles(directory);
            if (
                packagedDirectory != null
                && !string.Equals(
                    Path.GetFullPath(packagedDirectory),
                    Path.GetFullPath(directory),
                    StringComparison.OrdinalIgnoreCase
                )
            )
                files = BundledResources.JsonFiles(packagedDirectory)
                    .Where(file => file.Bundled)
                    .Concat(files);
            foreach (var (path, isDefault) in files)
            {
                try
                {
                    if (new FileInfo(path).Length > 256_000)
                        throw new IOException("Theme file exceeds 256 KB.");
                    var definition = Parse(File.ReadAllText(path));
                    if (definition.Id != Path.GetFileNameWithoutExtension(path))
                        throw new JsonException("Theme ID does not match its filename.");
                    if (next.TryGetValue(definition.Id, out var bundled))
                    {
                        // A later file can override parts of an earlier palette without repeating the whole definition.
                        // 后加载的文件可覆盖先前调色板的部分颜色，而无需重复整份定义。
                        foreach (var pair in definition.Colors)
                            bundled.Colors[pair.Key] = pair.Value;
                        foreach (var pair in definition.Light)
                            bundled.Light[pair.Key] = pair.Value;
                        foreach (var pair in definition.Dark)
                            bundled.Dark[pair.Key] = pair.Value;
                        bundled.DisplayName = definition.DisplayName;
                    }
                    else
                        next.Add(definition.Id, definition);
                    if (isDefault)
                        shipped.Add(definition.Id);
                }
                catch (Exception ex)
                    when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    diagnostic?.Invoke(
                        "Theme file ignored: "
                            + Path.GetRelativePath(directory, path)
                            + " · "
                            + ex.Message
                    );
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            diagnostic?.Invoke("Theme directory unavailable: " + ex.Message);
        }
        definitions = next;
        embeddedIds = embedded;
        builtIns = shipped;
    }

    // Parses and validates theme JSON: version, ID format, display name, color tokens, and values must all be legal.
    // 解析并校验主题 JSON：版本、ID 格式、显示名称、颜色令牌与取值均须合法。
    static Definition Parse(string json)
    {
        var definition =
            JsonSerializer.Deserialize<Definition>(json, Options)
            ?? throw new JsonException("Empty theme file.");
        if (
            definition.Version != 1
            || !Regex.IsMatch(definition.Id ?? "", "^[a-z][a-z0-9_-]{0,63}$")
            || definition.Id is "native" or "custom"
            || string.IsNullOrWhiteSpace(definition.DisplayName)
            || definition.DisplayName.Length > 80
            || definition.DisplayName.Any(char.IsControl)
        )
            throw new JsonException("Invalid theme metadata or reserved theme ID.");
        foreach (var colors in new[] { definition.Colors, definition.Light, definition.Dark })
        {
            if (
                colors == null
                || colors.Count > 256
                || colors.Any(p =>
                    !Regex.IsMatch(p.Key, "^[A-Za-z][A-Za-z0-9]*$")
                    || !Regex.IsMatch(p.Value ?? "", "^#[0-9A-Fa-f]{6}$")
                )
            )
                throw new JsonException("Theme colors must use token names and #RRGGBB values.");
        }
        if (definition.Colors.Count + definition.Light.Count + definition.Dark.Count == 0)
            throw new JsonException("Theme has no colors.");
        return definition;
    }

    // Resolves a color token: prefers the theme itself (light/dark → base), falls back to the craft theme
    // when missing, and returns the original value as a last resort. native/custom themes return the original value directly.
    // 解析颜色令牌：优先主题自身（浅色/深色 → 基础），缺失时回退到 craft 主题，
    // 仍缺失则返回原始值。native/custom 主题直接返回原始值。
    public string Resolve(string id, string token, bool light, string original)
    {
        if (id is "native" or "custom")
            return original;
        if (definitions.TryGetValue(id, out var definition))
        {
            var modes = light ? definition.Light : definition.Dark;
            if (modes.TryGetValue(token, out var value))
                return value;
            if (definition.Colors.TryGetValue(token, out value))
                return value;
        }
        // External palettes may omit colors; missing files and unknown IDs fall back to the Fresh green.
        // 外部调色板可能省略颜色；缺失的文件与未知 ID 回退到 Fresh 绿色。
        if (definitions.TryGetValue("craft", out var fallback))
        {
            var modes = light ? fallback.Light : fallback.Dark;
            if (modes.TryGetValue(token, out var value))
                return value;
            if (fallback.Colors.TryGetValue(token, out value))
                return value;
        }
        return original;
    }
}