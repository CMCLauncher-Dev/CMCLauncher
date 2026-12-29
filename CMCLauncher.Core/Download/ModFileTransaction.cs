// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// MOD 文件事务：负责 MOD 安装/更新时的文件替换事务，包括已安装 MOD 的
// 枚举、语义化版本比较、带回滚机制的原子提交（失败时恢复原文件），
// 以及将旧文件移入回收站。
//
// Mod file transaction: handles file replacement transactions during mod
// installation/updates, including enumeration of installed mods, semantic
// version comparison, atomic commit with rollback (restoring original files
// on failure), and moving old files to the trash.
// ============================================================================

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CMCLauncher.Platform;
using CMCLauncher.Plugins;

namespace CMCLauncher;

internal static class ModFileTransaction
{
    internal sealed record Installed(string Path, bool Enabled, HashSet<string> Ids)
    {
        public bool MatchesRecord(JsonNode? record)
        {
            var filename = System.IO.Path.GetFileName(Path);
            if (filename.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
                filename = filename[..^9];
            return JavaManager.PathComparer.Equals(record.S("file"), filename);
        }
    }

    internal static Installed[] ReadInstalled(string game) => ContentManager.ListFiles(game, "mod")
        .Select(item => (Item: item, Path: ContentManager.Locate(game, "mod", null, item.File)))
        .Select(entry => new Installed(entry.Path, entry.Item.Enabled, ContentManager.ModIds(entry.Path)))
        .ToArray();

    // Only replace a dependency when the required version can be shown to be newer.
    internal static bool IsNewer(string required, string installed) =>
        CompareVersions(required, installed) > 0;

    internal static int? CompareVersions(string left, string right)
    {
        static string Normalize(string value)
        {
            value = value.Trim().TrimStart('v', 'V');
            return Regex.Replace(value, @"^([0-9]+)(\.[0-9]+)?(?=$|[+-])",
                match => match.Value + (match.Groups[2].Success ? ".0" : ".0.0"));
        }

        try
        {
            return new SemVersion(Normalize(left)).CompareTo(new(Normalize(right)));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    internal sealed record Change(string Source, string Target, HashSet<string> Ids,
        Installed[] Replaced, JsonObject Record);

    // 两个下载源共用同一份 Mod 清单。只在读取快照和提交事务时加锁，网络请求可并行。
    // Both providers share the same on-disk index. Hold the gate only for a snapshot
    // or a transaction, never while fetching a project or its dependencies.
    static readonly AsyncGate[] gates = Enumerable.Range(0, 64).Select(_ => new AsyncGate()).ToArray();

    static AsyncGate Gate(string game) => gates[StringComparer.OrdinalIgnoreCase.GetHashCode(
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(game))) & (gates.Length - 1)];

    internal static async Task<(JsonArray Records, Installed[] Installed)> Snapshot(string game, CancellationToken ct)
    {
        await new BackgroundWork(ct);
        using var lease = await Gate(game).EnterAsync(ct);
        var records = await ModrinthService.ReadModRecords(Path.Combine(game, ".craft-mods-native.json"), ct);
        return (records, ReadInstalled(game));
    }

    internal static async Task CommitInstall(string game, string rootProject, IEnumerable<Change> changes,
        JsonArray original, CancellationToken ct, Func<string, string, Task> retire)
    {
        await new BackgroundWork(ct);
        using var lease = await Gate(game).EnterAsync(ct);
        var current = await ModrinthService.ReadModRecords(Path.Combine(game, ".craft-mods-native.json"), ct);
        var installed = ReadInstalled(game);
        var pending = new List<Change>();
        foreach (var change in changes)
        {
            ct.ThrowIfCancellationRequested();
            var id = change.Record.S("project");
            var tracked = current.Items().Where(row => row.S("project") == id).ToArray();
            // 其他任务可能已装好同一依赖。仅当版本和 Mod 标识均一致时才复用。
            // An overlapping install may already have committed this exact dependency.
            if (id != rootProject && tracked.Any(row => row.S("version") == change.Record.S("version")
                && installed.Any(mod => mod.MatchesRecord(row) && mod.Ids.SetEquals(change.Ids))))
                continue;
            bool SamePath(Installed a, Installed b) => JavaManager.PathComparer.Equals(a.Path, b.Path);
            bool ConflictingFile(Installed mod) =>
                !change.Replaced.Any(old => SamePath(mod, old))
                && (mod.Ids.Overlaps(change.Ids) || JavaManager.PathComparer.Equals(mod.Path, change.Target)
                    || tracked.Any(mod.MatchesRecord));

            // 下载期间其他任务可能已替换旧文件。提交前对比标识和清单记录，避免覆盖新版本。
            // Recheck identities and index entries before replacing files that another install may have updated.
            bool ChangedSinceSnapshot(Installed old)
            {
                if (!installed.Any(mod => SamePath(mod, old) && mod.Ids.SetEquals(old.Ids)))
                    return true;
                var before = original.Items().Where(old.MatchesRecord).Select(row => row.ToJsonString());
                var now = current.Items().Where(old.MatchesRecord).Select(row => row.ToJsonString());
                return !before.SequenceEqual(now);
            }

            if (installed.Any(ConflictingFile) || change.Replaced.Any(ChangedSinceSnapshot))
                throw new IOException("Mod installation conflict: " + Path.GetFileName(change.Target));
            pending.Add(change);
        }
        var replaced = pending.SelectMany(change => change.Replaced).Distinct().ToArray();
        var projects = pending.Select(change => change.Record.S("project")).ToHashSet(StringComparer.Ordinal);
        // 基于最新清单合并本次变更，保留其他任务在下载期间提交的项目。
        // Merge into the latest index to preserve projects committed while this download was in progress.
        var updated = new JsonArray(current.Items()
            .Where(row => !projects.Contains(row.S("project")) && !replaced.Any(mod => mod.MatchesRecord(row)))
            .Select(row => row.DeepClone()).ToArray());
        foreach (var change in pending)
            updated.Add(change.Record);
        await Commit(game, pending.Select(change => (change.Source, change.Target)),
            replaced.Select(mod => mod.Path), updated, ct, retire);
    }

    internal static async Task Commit(
        string game,
        IEnumerable<(string Source, string Target)> files,
        IEnumerable<string> replacements,
        JsonArray records,
        CancellationToken ct,
        Func<string, string, Task> retire
    )
    {
        var added = new List<string>();
        var moved = new List<(string Original, string Saved)>();
        var rollback = Store.SafePath(game, ".mod-rollback-" + Guid.NewGuid().ToString("N"));
        try
        {
            foreach (var path in replacements.Distinct(JavaManager.PathComparer))
            {
                ct.ThrowIfCancellationRequested();
                var saved = Store.SafePath(rollback, Path.GetRelativePath(game, path));
                Directory.CreateDirectory(Path.GetDirectoryName(saved)!);
                File.Move(path, saved);
                moved.Add((path, saved));
            }
            foreach (var (source, target) in files)
            {
                ct.ThrowIfCancellationRequested();
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(source, target);
                added.Add(target);
            }
            ct.ThrowIfCancellationRequested();
            await Store.AtomicJson(Path.Combine(game, ".craft-mods-native.json"), records);
        }
        catch
        {
            foreach (var target in added.AsEnumerable().Reverse())
                File.Delete(target);
            foreach (var (original, saved) in moved.AsEnumerable().Reverse())
                File.Move(saved, original);
            if (Directory.Exists(rollback))
                Directory.Delete(rollback, true);
            throw;
        }

        var failures = new List<Exception>();
        foreach (var (original, saved) in moved)
        {
            try
            {
                await retire(original, saved);
            }
            catch (Exception ex)
            {
                failures.Add(ex);
            }
        }
        if (failures.Count != 0)
            throw new IOException($"Mods were installed, but some old files could not be moved to the recycle bin. They are in {rollback}.",
                new AggregateException(failures));
        if (Directory.Exists(rollback))
            Directory.Delete(rollback, true);
    }

    internal static Task Recycle(string original, string saved) =>
        LauncherPlatform.Current.MoveToTrash(saved);
}
