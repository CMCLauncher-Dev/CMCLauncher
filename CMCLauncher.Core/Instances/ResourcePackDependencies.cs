// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 资源包依赖检查与导入：解析资源包声明的依赖（Mod/资源包），检测实例中
// 缺失的依赖项与自定义实体模型（CEM）支持情况；导入时持久化依赖记录，
// 并在用户拒绝警告时中止导入。
//
// Resource pack dependency checking and import: resolves dependencies declared
// by a resource pack (mods/resource packs), detects missing dependencies and
// custom entity model (CEM) support in an instance; persists dependency
// records on import and aborts the import when the user declines a warning.
// ============================================================================

using System.IO.Compression;
using System.Text.Json;

namespace CMCLauncher;

public sealed record ResourcePackDependency(string Name, string? Url, string Project, string Version, string[] Files);
public sealed class ResourcePackInstallDeclinedException : OperationCanceledException;
public sealed record ResourcePackWarning(string Pack, IReadOnlyList<ResourcePackDependency> Missing, bool CustomEntityModels);

public static class ResourcePackDependencies
{
    public static Uri EntityModelFeaturesProject { get; } = new("https://modrinth.com/mod/entity-model-features");
    public static Uri OptiFineDownloads { get; } = new("https://optifine.net/downloads");

    public static Uri? ProjectLink(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        uri.UserInfo.Length == 0 && uri.Host is "modrinth.com" or "curseforge.com" or "www.curseforge.com"
            ? uri : null;

    private sealed record PackRecord(string Project, string Version, long Length, ResourcePackDependency[] Dependencies);

    private static string RecordPath(string game, string file)
    {
        var name = Path.GetFileName(file);
        if (name.EndsWith(".zip.disabled", StringComparison.OrdinalIgnoreCase))
            name = name[..^9];
        return Store.SafePath(game, ".cmc-resourcepack-dependencies/" + name + ".json");
    }

    private static async Task<PackRecord?> ReadAsync(string game, string path, CancellationToken token)
    {
        if (!File.Exists(path))
            return null;
        try
        {
            await using var input = File.OpenRead(RecordPath(game, path));
            if (input.Length > 1024 * 1024)
                return null;
            var record = await JsonSerializer.DeserializeAsync<PackRecord>(input, cancellationToken: token);
            return record?.Length == new FileInfo(path).Length ? record : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    public static async Task ImportAsync(string game, Instance instance, string pack, string project, string version,
        ResourcePackDependency[] declared, Func<ResourcePackWarning, CancellationToken, Task<bool>>? confirm,
        CancellationToken token)
    {
        if (confirm is not null)
        {
            var warning = await CheckAsync(game, instance, pack, token, declared);
            if (warning is not null && !await confirm(warning, token))
                throw new ResourcePackInstallDeclinedException();
        }
        token.ThrowIfCancellationRequested();
        ContentManager.Import(game, "resourcepack", null, [pack]);
        if (project.Length > 0)
            await Store.AtomicJson(RecordPath(game, pack), JsonSerializer.SerializeToNode(
                new PackRecord(project, version, new FileInfo(pack).Length, declared))!);
    }

    public static async Task<ResourcePackWarning?> CheckAsync(string game, Instance instance, string pack,
        CancellationToken token = default, ResourcePackDependency[]? declared = null)
    {
        declared ??= (await ReadAsync(game, pack, token))?.Dependencies ?? [];
        var packs = ContentManager.ListFiles(game, "resourcepack").Where(item => item.Enabled).ToArray();
        var mods = ContentManager.ListFiles(game, "mod").Where(item => item.Enabled).ToArray();
        var enabledFiles = packs.Concat(mods).Select(item => item.File).ToHashSet(JavaManager.PathComparer);
        var installed = new HashSet<(string Project, string Version)>();
        if (declared.Length > 0)
        {
            var trackedMods = await ModrinthService.ReadModRecords(Path.Combine(game, ".craft-mods-native.json"), token);
            foreach (var record in trackedMods.Items().Where(record => mods.Any(mod => JavaManager.PathComparer.Equals(mod.File, record.S("file")))))
                installed.Add((record.S("project"), record.S("version")));
            foreach (var entry in packs)
                if (await ReadAsync(game, ContentManager.Locate(game, "resourcepack", null, entry.File), token) is { } record)
                    installed.Add((record.Project, record.Version));
        }
        var missing = declared.Where(dependency =>
            !dependency.Files.Any(enabledFiles.Contains) && (dependency.Project.Length == 0 ||
            !installed.Any(entry => entry.Project == dependency.Project &&
                (dependency.Version.Length == 0 || entry.Version == dependency.Version)))).ToArray();
        var cem = await Task.Run(() => ContainsCustomEntityModels(pack) &&
            !HasCustomEntityModelSupport(instance, game, mods), token);
        return missing.Length > 0 || cem ? new(Path.GetFileName(pack), missing, cem) : null;
    }

    private static bool HasCustomEntityModelSupport(Instance instance, string game, ContentItem[] mods)
    {
        foreach (var mod in mods)
        {
            var path = ContentManager.Locate(game, "mod", null, mod.File);
            if (ContentManager.ModIds(path).Overlaps(["entity_model_features", "optifine", "custom_entity_models", "cem"]))
                return true;
            try
            {
                using var zip = ZipFile.OpenRead(path);
                if (zip.GetEntry("optifine/OptiFineClassTransformer.class") is not null ||
                    zip.GetEntry("optifine/OptiFineTransformationService.class") is not null)
                    return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
        }
        return ContentManager.HasOptiFineLibrary(instance, game);
    }

    private static bool ContainsCustomEntityModels(string path)
    {
        static bool IsModel(string name)
        {
            var normalized = "/" + name.Replace('\\', '/');
            return (normalized.Contains("/optifine/cem/", StringComparison.OrdinalIgnoreCase) ||
                normalized.Contains("/mcpatcher/cem/", StringComparison.OrdinalIgnoreCase)) &&
                (normalized.EndsWith(".jem", StringComparison.OrdinalIgnoreCase) ||
                    normalized.EndsWith(".jpm", StringComparison.OrdinalIgnoreCase));
        }
        try
        {
            if (Directory.Exists(path))
            {
                var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 12,
                    AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
                return Directory.EnumerateFiles(path, "*", options).Take(100_000)
                    .Any(file => IsModel(Path.GetRelativePath(path, file)));
            }
            using var zip = ZipFile.OpenRead(path);
            return zip.Entries.Any(entry => IsModel(entry.FullName));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { return false; }
    }
}
