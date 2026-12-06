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

// 资源包依赖项：名称、来源链接、所属项目、版本以及关联文件列表。
// A resource pack dependency: name, source URL, owning project, version and related files.
public sealed record ResourcePackDependency(string Name, string? Url, string Project, string Version, string[] Files);

// 用户在警告确认框中拒绝导入时抛出，用于中止资源包安装流程。
// Thrown when the user declines the import in the warning dialog, aborting the install.
public sealed class ResourcePackInstallDeclinedException : OperationCanceledException;

// 资源包警告：缺失的依赖项列表，以及是否包含自定义实体模型（CEM）。
// A resource pack warning: the list of missing dependencies and whether it contains CEMs.
public sealed record ResourcePackWarning(string Pack, IReadOnlyList<ResourcePackDependency> Missing, bool CustomEntityModels);

public static class ResourcePackDependencies
{
    // 提供 CEM 支持的代表性 Mod 与 OptiFine 下载页，用于在警告中给出安装指引。
    // Representative CEM-supporting mod and OptiFine download page, used to guide installation in warnings.
    public static Uri EntityModelFeaturesProject { get; } = new("https://modrinth.com/mod/entity-model-features");
    public static Uri OptiFineDownloads { get; } = new("https://optifine.net/downloads");

    // 仅当值为合法的 https 链接且主机属于 Modrinth/CurseForge 时返回该 Uri，否则返回 null。
    // Returns the Uri only when the value is a valid https link on Modrinth/CurseForge, otherwise null.
    public static Uri? ProjectLink(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        uri.UserInfo.Length == 0 && uri.Host is "modrinth.com" or "curseforge.com" or "www.curseforge.com"
            ? uri : null;

    // 持久化的资源包依赖记录：项目、版本、文件长度（用于失效检测）与依赖项数组。
    // Persisted resource pack dependency record: project, version, file length (for invalidation) and dependencies.
    private sealed record PackRecord(string Project, string Version, long Length, ResourcePackDependency[] Dependencies);

    // 计算依赖记录 JSON 的存储路径；被禁用的 .zip.disabled 文件会还原为 .zip 名称。
    // Computes the storage path for the dependency JSON; disabled .zip.disabled files are renamed back to .zip.
    private static string RecordPath(string game, string file)
    {
        var name = Path.GetFileName(file);
        if (name.EndsWith(".zip.disabled", StringComparison.OrdinalIgnoreCase))
            name = name[..^9];
        return Store.SafePath(game, ".cmc-resourcepack-dependencies/" + name + ".json");
    }

    // 读取依赖记录；文件缺失、超过 1MB、解析失败或文件长度已变化（资源包被替换）时返回 null。
    // Reads the dependency record; returns null when the file is missing, over 1MB, fails to parse,
    // or the file length has changed (the pack was replaced).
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

    // 导入资源包：先执行依赖检查，若存在警告且用户拒绝则中止；
    // 否则将资源包导入实例，并在声明了项目时持久化依赖记录。
    // Imports a resource pack: runs the dependency check first and aborts if a warning is declined;
    // otherwise imports the pack into the instance and persists the dependency record when a project is declared.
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

    // 检查资源包依赖：收集已启用的资源包与 Mod，构建已安装项目集合，
    // 找出声明中既无对应文件、也无匹配已安装项目的缺失项；
    // 同时检测资源包是否包含 CEM 而实例又缺乏 CEM 支持。
    // Checks resource pack dependencies: gathers enabled packs and mods, builds the installed project set,
    // and finds declared items that have neither a matching file nor an installed project;
    // also detects whether the pack contains CEMs while the instance lacks CEM support.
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

    // 判断实例是否具备 CEM 支持：任一已启用 Mod 的 ID 命中已知 CEM 插件，
    // 或其压缩包内含 OptiFine 类变换器，或实例加载了 OptiFine 库。
    // Determines whether the instance supports CEMs: any enabled mod's id matches a known CEM plugin,
    // its archive contains an OptiFine class transformer, or the instance loads the OptiFine library.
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

    // 检测资源包（目录或 zip）中是否包含 CEM 模型文件（.jem/.jpm，位于 optifine/cem 或 mcpatcher/cem 下）。
    // Detects whether a resource pack (directory or zip) contains CEM model files
    // (.jem/.jpm under optifine/cem or mcpatcher/cem).
    private static bool ContainsCustomEntityModels(string path)
    {
        // 判定单个路径是否为 CEM 模型：路径需位于 cem 目录且扩展名为 .jem 或 .jpm。
        // Determines whether a single path is a CEM model: it must be under a cem directory with a .jem or .jpm extension.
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
