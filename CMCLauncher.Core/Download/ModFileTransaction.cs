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
