// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 本地实例刷新：按需重扫已注册的 Minecraft 目录，登记其他启动器或手动放入
// 的新版本，并校验选中实例的文件是否仍然存在。
//
// Local instance refresh: re-scans the registered Minecraft directories on
// demand, registers versions installed by other launchers or by hand, and
// checks that the selected instance still has its files.
// ============================================================================

namespace CMCLauncher;

/// <summary>
/// 本地实例刷新结果：新增实例数、无法解析的版本数与选中项是否被修正。
/// </summary>
/// <summary>
/// Local instance refresh result: number of added instances, versions that
/// could not be parsed, and whether the selection was repaired.
/// </summary>
public sealed record LocalInstanceRefreshResult(int Added, int Failed, bool SelectionRepaired);

public sealed partial class LauncherCore
{
    readonly SemaphoreSlim localInstanceRegistration = new(1);

    // Keep explicit imports and automatic refreshes serialized through the save.
    public async Task<LocalInstanceScan> RegisterLocalInstances(
        string path,
        bool selectDefault,
        CancellationToken ct = default,
        Action<string>? diagnostic = null
    )
    {
        await localInstanceRegistration.WaitAsync(ct);
        try
        {
            var scan = await ScanLocalInstances(path, ct, diagnostic);
            ct.ThrowIfCancellationRequested();
            var config = store.Config;
            var previousRoot = config.Settings.MinecraftRoot;
            var directory = new MinecraftDirectory { Path = scan.Root };
            var normalizedRoot = Normalize(scan.Root);
            var addDirectory = !config.MinecraftDirectories.Any(record =>
                string.Equals(Normalize(record.Path), normalizedRoot, StringComparison.OrdinalIgnoreCase)
            );
            var pinned = selectDefault ? store.PinCurrentStorage() : [];
            if (addDirectory)
                config.MinecraftDirectories.Add(directory);
            if (selectDefault)
                config.Settings.MinecraftRoot = scan.Root;
            config.Instances.AddRange(scan.Instances);
            try
            {
                await store.Save();
            }
            catch
            {
                if (selectDefault)
                    config.Settings.MinecraftRoot = previousRoot;
                foreach (var instance in pinned)
                    instance.StorageRoot = null;
                if (addDirectory)
                    config.MinecraftDirectories.Remove(directory);
                foreach (var instance in scan.Instances)
                    config.Instances.Remove(instance);
                throw;
            }
            return scan;
        }
        finally
        {
            localInstanceRegistration.Release();
        }
    }

    /// <summary>
    /// 刷新实例列表：遍历已注册的目录（含库目录、当前 .minecraft 与实例存储
    /// 目录），把尚未登记的本地版本加入配置并保存。扫描只读版本 JSON，不下载、
    /// 不移动文件；损坏的版本只计入失败数，不中断其他目录。已登记的实例会被
    /// 跳过，重复调用不会产生重复记录。
    /// </summary>
    /// <summary>
    /// Refreshes the instance list: walks the registered directories (the
    /// library, the current .minecraft and the instance storage directories),
    /// adds local versions that are not registered yet, and saves the result.
    /// The scan only reads version JSON files; nothing is downloaded or moved.
    /// Broken versions only increment the failure count and never stop the
    /// other directories. Known instances are skipped, so repeated calls cannot
    /// create duplicates.
    /// </summary>
    /// <param name="ct">取消令牌。/ The cancellation token.</param>
    /// <param name="diagnostic">诊断输出。/ Diagnostic output.</param>
    public async Task<LocalInstanceRefreshResult> RefreshLocalInstances(
        CancellationToken ct = default,
        Action<string>? diagnostic = null
    )
    {
        await localInstanceRegistration.WaitAsync(ct);
        try
        {
            return await RefreshRegisteredDirectories(ct, diagnostic);
        }
        finally
        {
            localInstanceRegistration.Release();
        }
    }

    async Task<LocalInstanceRefreshResult> RefreshRegisteredDirectories(
        CancellationToken ct,
        Action<string>? diagnostic
    )
    {
        var roots = new MinecraftDirectoryManager(store)
            .List()
            .Select(record => record.Path)
            .Select(Normalize)
            .Where(path => path != null && Directory.Exists(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var added = new List<Instance>();
        var failed = 0;
        foreach (var root in roots)
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                var scan = await ScanLocalInstances(root!, ct, diagnostic);
                ct.ThrowIfCancellationRequested();
                // 立即登记，使后续目录不会为同一个版本目录再建一条记录。
                // Register right away so a later directory cannot create a
                // second record for the same version folder.
                store.Config.Instances.AddRange(scan.Instances);
                added.AddRange(scan.Instances);
                failed += scan.Failed;
            }
            catch (OperationCanceledException)
            {
                foreach (var instance in added)
                    store.Config.Instances.Remove(instance);
                throw;
            }
            catch (Exception ex)
                when (ex is not OperationCanceledException and not OutOfMemoryException)
            {
                // 目录在扫描期间被移除或无法访问，其余目录照常刷新。
                // A directory removed or blocked during the scan must not stop
                // the remaining directories.
                failed++;
                diagnostic?.Invoke($"Local directory skipped: {root}; {ex.Message}");
            }
        }
        var previousSelected = store.Config.SelectedInstanceId;
        var repaired = EnsureSelectedInstance();
        if (added.Count > 0 || repaired)
        {
            try
            {
                await store.Save();
            }
            catch
            {
                foreach (var instance in added)
                    store.Config.Instances.Remove(instance);
                store.Config.SelectedInstanceId = previousSelected;
                throw;
            }
        }
        return new(added.Count, failed, repaired);
    }

    /// <summary>
    /// 校验选中的实例是否还有文件：版本 JSON 或游戏目录消失时改选第一个可用
    /// 的实例；没有可用替代则保留原记录，文件可能稍后恢复。只改内存中的选择，
    /// 保存由调用方负责。
    /// </summary>
    /// <summary>
    /// Verifies that the selected instance still has its files: when the
    /// version JSON or the game directory is gone it selects the first usable
    /// instance instead. Without an alternative the record is kept because the
    /// files may come back. Only the in-memory selection changes; the caller
    /// saves.
    /// </summary>
    /// <returns>选中项是否被修正。/ Whether the selection was repaired.</returns>
    public bool EnsureSelectedInstance()
    {
        var selected = store.Config.SelectedInstanceId;
        if (string.IsNullOrEmpty(selected))
            return false;
        var instances = store.Config.Instances;
        var current = instances.FirstOrDefault(instance => instance.Id == selected);
        if (current != null && InstanceFilesExist(current))
            return false;
        var replacement = instances.FirstOrDefault(InstanceFilesExist);
        if (replacement == null || replacement == current)
            return false;
        store.Config.SelectedInstanceId = replacement.Id;
        return true;
    }

    // 规范化已注册目录；无效路径（例如已卸载的网络驱动器）直接忽略。
    // Normalizes a registered directory; invalid paths are ignored.
    static string? Normalize(string path)
    {
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch (Exception ex)
            when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    // 实例是否还有文件：导入实例看版本档案，其余看游戏目录。没有本地目录的
    // 记录、以及无法安全判断的路径按“存在”处理，避免误切换选中项。
    // Whether the instance still has files: imported instances are judged by
    // their version profile, the rest by their game directory. Records without
    // a local directory, and paths that cannot be inspected, count as existing
    // so the selection is never switched by accident.
    bool InstanceFilesExist(Instance instance)
    {
        try
        {
            if (instance.ImportRoot is { } root && instance.VersionId is { Length: > 0 } id)
                return File.Exists(Store.SafePath(root, $"versions/{id}/{id}.json"));
            var directory = instance.Directory;
            if (string.IsNullOrEmpty(directory))
                return true;
            return Directory.Exists(directory);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            DebugLog?.Invoke($"Instance availability check skipped: {instance.Name}; {ex.Message}");
            return true;
        }
    }
}
