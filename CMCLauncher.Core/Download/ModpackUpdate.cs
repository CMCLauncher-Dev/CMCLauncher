// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 整合包增量更新：对比新旧文件哈希，仅替换有变化的文件，支持回滚。
// 通过文件索引（.cmc-modpack-files.json）追踪已安装文件，避免全量覆盖。
//
// Incremental modpack updates: compares old and new file hashes, replacing
// only changed files with rollback support. Tracks installed files via a
// file index (.cmc-modpack-files.json) to avoid full overwrites.
// ============================================================================

using System.IO.Compression;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CMCLauncher;

/// <summary>
/// 整合包更新结果：新增、替换、移除和未变化的文件数量。
/// </summary>
/// <summary>
/// Modpack update result: counts of added, replaced, removed, and unchanged
/// files.
/// </summary>
public sealed record ModpackUpdateResult(int Added, int Replaced, int Removed, int Unchanged);

public sealed partial class ModrinthService
{
    // 文件索引文件名，记录已安装文件的 SHA256 哈希。
    // File index name, recording SHA256 hashes of installed files.
    const string PackFileIndex = ".cmc-modpack-files.json";
    static readonly SemaphoreSlim packUpdateGate = new(1, 1);
    static readonly HashSet<string> protectedPackRoots = new(StringComparer.OrdinalIgnoreCase)
    {
        "saves", "screenshots", "logs", "crash-reports", "backups",
        "options.txt", "optionsof.txt", "optionsshaders.txt", "servers.dat", "servers.dat_old",
        "libraries", "versions", "assets", "runtime", "PCL", "hmclversion.cfg",
    };

    // 判断相对路径是否属于可更新的整合包文件（排除存档、日志、配置等受保护路径）。
    // Determines whether a relative path belongs to an updatable modpack file
    // (excluding protected paths like saves, logs, configs, etc.).
    static bool UpdatablePackPath(string relative)
    {
        var path = relative.Replace('\\', '/');
        var parts = path.Split('/');
        var root = parts[0];
        if (root.Equals("saves", StringComparison.OrdinalIgnoreCase))
            return parts.Length >= 4 && parts[2].Equals("datapacks", StringComparison.OrdinalIgnoreCase);
        return !root.StartsWith('.') && !protectedPackRoots.Contains(root)
            && (root.Length != path.Length || !Path.GetExtension(root).Equals(".json", StringComparison.OrdinalIgnoreCase)
                && !Path.GetExtension(root).Equals(".jar", StringComparison.OrdinalIgnoreCase));
    }

    // 判断文件路径是否适用于当前游戏目录（存档路径需验证目录存在）。
    // Determines whether a file path applies to the current game directory
    // (save paths require directory existence verification).
    static bool ApplicablePackPath(string game, string relative)
    {
        if (!UpdatablePackPath(relative))
            return false;
        var parts = relative.Replace('\\', '/').Split('/');
        return !parts[0].Equals("saves", StringComparison.OrdinalIgnoreCase)
            || Directory.Exists(Store.SafePath(game, string.Join('/', parts.Take(2))));
    }

    // 判断路径是否为 mods/ 目录下的顶层 JAR 文件。
    // Determines whether the path is a top-level JAR file in the mods/
    // directory.
    static bool IsModJar(string path) =>
        path.StartsWith("mods/", StringComparison.OrdinalIgnoreCase)
        && path.IndexOf('/', "mods/".Length) < 0
        && path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase);

    // 提取 MOD 文件的身份标识（modid 列表），用于检测同名替换。
    // Extracts the identity of a MOD file (list of modids), used to detect
    // same-identity replacements.
    static string? ModIdentity(string path)
    {
        var ids = ContentManager.ModIds(path);
        return ids.Count == 0 ? null : string.Join("\n", ids.OrderBy(id => id, StringComparer.OrdinalIgnoreCase));
    }

    // 计算文件的哈希值（十六进制字符串）。
    // Computes the hash of a file (hex string).
    static async Task<string> HashPackFile(string path, HashAlgorithm algorithm, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await StreamHash.ComputeAsync(algorithm, stream, ct));
    }

    // 索引目录下所有可更新文件，返回相对路径 → SHA256 哈希的映射。
    // Indexes all updatable files in a directory, returning a mapping of
    // relative path → SHA256 hash.
    static async Task<Dictionary<string, string>> IndexPackFiles(string root, CancellationToken ct)
    {
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (UpdatablePackPath(relative))
                files.Add(relative, await HashPackFile(path, SHA256.Create(), ct));
        }
        return files;
    }

    // 验证已安装文件与清单中记录的哈希是否一致，一致则返回其 SHA256。
    // Verifies that an installed file matches the hash recorded in the
    // manifest; returns its SHA256 if consistent.
    static async Task<string?> ExistingPackFileHash(string existing, JsonNode file, CancellationToken ct)
    {
        var source = Store.SafePath(existing, file.S("path"));
        if (!File.Exists(source))
            return null;
        var hash = file["hashes"].S("sha512");
        var sha512 = hash.Length != 0;
        if (!sha512)
            hash = file["hashes"].S("sha1");
        if (hash.Length == 0)
            return null;
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
        if (file["fileSize"]?.GetValue<long>() is long size && input.Length != size)
            return null;
        var algorithm = sha512 ? (HashAlgorithm)SHA512.Create() : SHA1.Create();
        var actual = Convert.ToHexString(await StreamHash.ComputeAsync(algorithm, input, ct));
        if (!hash.Equals(actual, StringComparison.OrdinalIgnoreCase))
            return null;
        input.Position = 0;
        return Convert.ToHexString(await StreamHash.ComputeAsync(SHA256.Create(), input, ct));
    }

    /// <summary>
    /// 对整合包执行增量更新：对比文件哈希，仅替换有变化的文件，失败时自动回滚。
    /// </summary>
    /// <summary>
    /// Performs an incremental update on a modpack: compares file hashes,
    /// replaces only changed files, and automatically rolls back on failure.
    /// </summary>
    public async Task<ModpackUpdateResult> UpdatePack(Instance instance, string file, CancellationToken ct)
    {
        await packUpdateGate.WaitAsync(ct);
        try { return await UpdatePackCore(instance, file, ct); }
        finally { packUpdateGate.Release(); }
    }

    async Task<ModpackUpdateResult> UpdatePackCore(Instance instance, string file, CancellationToken ct)
    {
        var (manifest, prefixes) = ReadPack(file, Path.GetFileNameWithoutExtension(file));
        var next = PackInstance(manifest);
        var game = Path.TrimEndingDirectorySeparator(Path.GetFullPath(store.GameDirectory(instance)));
        var storage = Path.TrimEndingDirectorySeparator(Path.GetFullPath(store.StorageDirectory(instance)));
        if (!Directory.Exists(game) || JavaManager.PathComparer.Equals(game, storage)
            || store.Config.Instances.Any(other => other.Id != instance.Id && JavaManager.PathComparer.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(store.GameDirectory(other))), game)))
            throw new IOException("Incremental modpack updates require a separate game directory.");
        var runtimeChanged = instance.GameVersion != next.GameVersion || instance.Loader != next.Loader
            || (instance.LoaderVersion ?? "") != (next.LoaderVersion ?? "");
        var id = Guid.NewGuid().ToString("N");
        var work = Store.SafePath(Path.GetDirectoryName(game)!, ".cmc-modpack-update-" + id);
        var stage = Store.SafePath(work, "new");
        var backup = Store.SafePath(work, "backup");
        Directory.CreateDirectory(stage);
        var keepBackup = false;
        try
        {
            var reused = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using (var zip = ZipFile.OpenRead(file))
                await PreparePackContent(manifest, zip, prefixes, stage, ct, (game, reused));
            var nextIndex = await IndexPackFiles(stage, ct);
            foreach (var (relative, hash) in reused)
                nextIndex.TryAdd(relative, hash);
            var oldIndexPath = Store.SafePath(game, PackFileIndex);
            var oldIndex = File.Exists(oldIndexPath)
                ? JsonSerializer.Deserialize<Dictionary<string, string>>(await File.ReadAllTextAsync(oldIndexPath, ct))
                    ?? new Dictionary<string, string>()
                : new Dictionary<string, string>();
            var changes = new List<(string Path, bool Install)>();
            var removals = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int added = 0, replaced = 0, unchanged = 0;
            foreach (var (relative, hash) in nextIndex)
            {
                var target = Store.SafePath(game, relative);
                if (Directory.Exists(target))
                    throw new IOException("A game directory conflicts with a pack file: " + relative);
                if (File.Exists(target))
                {
                    if (hash == await HashPackFile(target, SHA256.Create(), ct))
                    {
                        unchanged++;
                        continue;
                    }
                    replaced++;
                }
                else
                    added++;
                if (!File.Exists(Store.SafePath(stage, relative)))
                    throw new IOException("A reused modpack file changed while preparing the update: " + relative);
                changes.Add((relative, true));
            }
            foreach (var (relative, installedHash) in oldIndex)
            {
                if (!ApplicablePackPath(game, relative) || nextIndex.ContainsKey(relative))
                    continue;
                var target = Store.SafePath(game, relative);
                if (File.Exists(target) && installedHash == await HashPackFile(target, SHA256.Create(), ct))
                {
                    removals.Add(relative);
                }
            }
            // 新的 JAR 文件名可能仍代表同一个 MOD（即使实例没有更新索引）。
            // A new JAR name can still represent the same mod, including on
            // an instance without an update index.
            var identities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var relative in nextIndex.Keys.Where(IsModJar))
            {
                ct.ThrowIfCancellationRequested();
                var staged = Store.SafePath(stage, relative);
                var identity = ModIdentity(File.Exists(staged) ? staged : Store.SafePath(game, relative));
                if (identity != null)
                    identities.Add(identity);
            }
            var mods = Store.SafePath(game, "mods");
            if (identities.Count > 0 && Directory.Exists(mods))
            {
                foreach (var path in Directory.EnumerateFiles(mods))
                {
                    ct.ThrowIfCancellationRequested();
                    var relative = "mods/" + Path.GetFileName(path);
                    if (IsModJar(relative) && !nextIndex.ContainsKey(relative) && !removals.Contains(relative)
                        && !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)
                        && ModIdentity(Store.SafePath(game, relative)) is { } identity && identities.Contains(identity))
                        removals.Add(relative);
                }
            }
            changes.AddRange(removals.Select(relative => (relative, false)));
            await Store.AtomicJson(Store.SafePath(stage, PackFileIndex), JsonSerializer.SerializeToNode(nextIndex)!);
            changes.Add((PackFileIndex, true));

            if (runtimeChanged)
            {
                next.StorageRoot = storage;
                next.Directory = game;
                await PreparePackRuntime(next, ct);
                var profile = await core.VersionFor(next, ct);
                if (JavaManager.PathComparer.Equals(Path.GetDirectoryName(game), Path.Combine(storage, "versions"))
                    && !store.Config.Instances.Any(other => other.Id != instance.Id
                        && other.ImportRoot is { } importRoot
                        && JavaManager.PathComparer.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(importRoot)), storage)
                        && JavaManager.PathComparer.Equals(other.VersionId, Path.GetFileName(game))))
                {
                    var profileId = Path.GetFileName(game);
                    var relative = profileId + ".json";
                    await Store.AtomicJson(Store.SafePath(stage, relative), LauncherCore.IsolatedProfile(next, profile, profileId));
                    changes.Add((relative, true));
                }
            }

            var applied = new List<(string Target, string? Backup, bool Installed)>();
            var previous = (instance.GameVersion, instance.Loader, instance.LoaderVersion, instance.VersionId,
                instance.PendingTransferredLoaderSetup, instance.ImportRoot, instance.StorageRoot,
                instance.Directory, instance.HasTransferredRuntime);
            try
            {
                foreach (var (relative, install) in changes)
                {
                    ct.ThrowIfCancellationRequested();
                    var target = Store.SafePath(game, relative);
                    string? saved = null;
                    if (File.Exists(target))
                    {
                        saved = Store.SafePath(backup, relative);
                        Directory.CreateDirectory(Path.GetDirectoryName(saved)!);
                        File.Move(target, saved);
                    }
                    applied.Add((target, saved, false));
                    if (install)
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        File.Move(Store.SafePath(stage, relative), target);
                        applied[^1] = (target, saved, true);
                    }
                }
                ct.ThrowIfCancellationRequested();
                if (runtimeChanged)
                {
                    instance.GameVersion = next.GameVersion;
                    instance.Loader = next.Loader;
                    instance.LoaderVersion = next.LoaderVersion;
                    instance.VersionId = next.VersionId;
                    instance.PendingTransferredLoaderSetup = false;
                    // 后续启动使用新运行时，但保留同一游戏目录。
                    // Resolve future launches from the new runtime while
                    // keeping the same game directory.
                    instance.ImportRoot = null;
                    instance.StorageRoot = storage;
                    instance.Directory = game;
                    instance.HasTransferredRuntime = false;
                    await store.Save();
                }
            }
            catch (Exception failure)
            {
                (instance.GameVersion, instance.Loader, instance.LoaderVersion, instance.VersionId,
                    instance.PendingTransferredLoaderSetup, instance.ImportRoot, instance.StorageRoot,
                    instance.Directory, instance.HasTransferredRuntime) = previous;
                var rollbackErrors = new List<Exception>();
                foreach (var (target, saved, installed) in applied.AsEnumerable().Reverse())
                {
                    try
                    {
                        if (installed)
                            File.Delete(target);
                        if (saved != null)
                            File.Move(saved, target);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        rollbackErrors.Add(ex);
                    }
                }
                if (rollbackErrors.Count > 0)
                {
                    keepBackup = true;
                    throw new AggregateException("Modpack rollback was incomplete. Backup: " + backup,
                        rollbackErrors.Prepend(failure));
                }
                throw;
            }
            return new(added, replaced, removals.Count, unchanged);
        }
        finally
        {
            if (!keepBackup)
            {
                try { Directory.Delete(work, true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Status?.Invoke("Could not remove modpack update staging directory: " + ex.Message);
                }
            }
        }
    }
}
