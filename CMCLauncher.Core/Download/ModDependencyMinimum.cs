// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// MOD 依赖最低版本要求：从 MOD 元数据（quilt.mod.json、fabric.mod.json、
// Forge/NeoForge mods.toml）中解析出依赖的最低版本约束，并提供版本比较、
// 升级判定与依赖文件校验能力。
//
// Mod dependency minimum requirements: parses minimum version constraints
// for dependencies from mod metadata (quilt.mod.json, fabric.mod.json,
// Forge/NeoForge mods.toml), and provides version comparison, upgrade
// detection, and dependency file validation.
// ============================================================================

using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CMCLauncher;

internal sealed record ModDependencyMinimum(string Id, string Version, bool Inclusive)
{
    internal bool IsSatisfiedBy(string installed) =>
        ModFileTransaction.CompareVersions(installed, Version) is int order
        && (order > 0 || Inclusive && order == 0);

    internal static bool RequiresUpgrade(IReadOnlyList<ModDependencyMinimum> minimums, ModFileTransaction.Installed mod)
    {
        var matching = minimums.Where(minimum => mod.Ids.Contains(minimum.Id)).ToArray();
        if (matching.Length == 0)
            return false;
        var installed = ContentManager.Inspect(mod.Path, "mod").Version;
        return matching.Any(minimum =>
            ModFileTransaction.CompareVersions(installed, minimum.Version) is int order
            && (order < 0 || order == 0 && !minimum.Inclusive));
    }

    internal static void Validate(IReadOnlyList<ModDependencyMinimum> minimums, HashSet<string> ids, string source)
    {
        var matching = minimums.Where(minimum => ids.Contains(minimum.Id)).ToArray();
        if (matching.Length == 0)
            return;
        var version = ContentManager.Inspect(source, "mod").Version;
        if (matching.Any(minimum => !minimum.IsSatisfiedBy(version)))
            throw new InvalidDataException("The selected dependency file does not satisfy the required mod version: " + Path.GetFileName(source));
    }

    internal static ModDependencyMinimum[] Read(string archive, string loader)
    {
        var result = new List<ModDependencyMinimum>();
        try
        {
            using var zip = ZipFile.OpenRead(archive);
            string? ReadEntry(string name)
            {
                var entry = zip.GetEntry(name);
                if (entry == null || entry.Length > 512 * 1024)
                    return null;
                using var reader = new StreamReader(entry.Open());
                return reader.ReadToEnd();
            }

            void Add(string id, string range)
            {
                // Use unambiguous lower bounds. Compound and alternative ranges
                // cannot be interpreted as a single minimum.
                var lower = Regex.Match(range.Trim(), @"^(>=|>)\s*([\w.+-]+)$");
                var maven = Regex.Match(range.Trim(), @"^([\[(])\s*([\w.+-]+)\s*,\s*\)$");
                var match = lower.Success ? lower : maven;
                if (match.Success && id.Length > 0
                    && ModFileTransaction.CompareVersions(match.Groups[2].Value, match.Groups[2].Value) == 0)
                    result.Add(new(id, match.Groups[2].Value, match.Groups[1].Value is ">=" or "["));
            }

            if (loader.Equals("quilt", StringComparison.OrdinalIgnoreCase)
                && ReadEntry("quilt.mod.json") is { } quilt)
            {
                foreach (var dependency in JsonNode.Parse(quilt)?["quilt_loader"]?["depends"].Items() ?? [])
                    if (dependency is JsonObject && dependency["versions"] is JsonValue value
                        && value.TryGetValue<string>(out var range))
                        Add(dependency.S("id"), range);
            }
            else if ((loader.Equals("fabric", StringComparison.OrdinalIgnoreCase)
                || loader.Equals("quilt", StringComparison.OrdinalIgnoreCase))
                && ReadEntry("fabric.mod.json") is { } fabric)
            {
                if (JsonNode.Parse(fabric)?["depends"] is JsonObject dependencies)
                    foreach (var (id, node) in dependencies)
                        if (node is JsonValue value && value.TryGetValue<string>(out var range))
                            Add(id, range);
            }
            else if ((ReadEntry("META-INF/neoforge.mods.toml") ?? ReadEntry("META-INF/mods.toml")) is { } forge)
            {
                foreach (Match block in Regex.Matches(forge,
                    @"(?ms)^\s*\[\[dependencies\.[^\r\n]+\]\]\s*(.*?)(?=^\s*\[|\z)"))
                {
                    var body = block.Groups[1].Value;
                    string Field(string name) => Regex.Match(body,
                        @"(?m)^\s*" + name + """\s*=\s*["']([^"'\r\n]+)["']""").Groups[1].Value;
                    if (Field("type") == "required" || Regex.IsMatch(body, @"(?m)^\s*mandatory\s*=\s*true\b"))
                        Add(Field("modId"), Field("versionRange"));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or InvalidOperationException)
        {
            // The catalog's required project/version still applies when metadata is unreadable.
        }
        return result.ToArray();
    }
}
