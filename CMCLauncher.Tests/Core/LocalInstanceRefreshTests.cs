// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 本地实例自动刷新测试：验证静默扫描能登记新版本、重复调用不产生重复记录，
// 以及启动时对选中实例存在性的校验。
//
// Local instance auto-refresh tests: verify that the silent scan registers new
// versions, that repeated calls never duplicate records, and that the startup
// availability check of the selected instance behaves as expected.
// ============================================================================

using CMCLauncher;

static class LocalInstanceRefreshTests
{
    static async Task<string> WriteVersion(string library, string id, string clientVersion)
    {
        var folder = Path.Combine(library, "versions", id);
        Directory.CreateDirectory(folder);
        var profile = Path.Combine(folder, id + ".json");
        await File.WriteAllTextAsync(
            profile,
            $$"""{"id":"{{id}}","clientVersion":"{{clientVersion}}","mainClass":"net.minecraft.client.main.Main"}"""
        );
        return profile;
    }

    public static async Task Run(string root, Action<bool, string> check)
    {
        var settings = Path.Combine(root, "settings");
        var store = new Store(settings);
        using var core = new LauncherCore(store);
        var firstProfile = await WriteVersion(store.Library, "1.20.1", "1.20.1");
        // 首次刷新登记启动器目录中新出现的版本，并落盘。
        // The first refresh registers a version that appeared in the launcher
        // library and persists the result.
        var first = await core.RefreshLocalInstances();
        check(
            first is { Added: 1, SelectionRepaired: false }
                && store.Config.Instances.Count == 1
                && store.Config.Instances[0].VersionId == "1.20.1"
                && store.Config.Instances[0].GameVersion == "1.20.1"
                && store.Config.Instances[0].Loader == "vanilla",
            "auto refresh registers new local versions with their metadata"
        );
        check(
            new Store(settings).Config.Instances.Count == 1,
            "auto refresh persists newly registered instances"
        );
        // 重复刷新是幂等的：已登记的实例被扫描跳过。
        // Repeated refreshes are idempotent because known instances are skipped.
        var second = await core.RefreshLocalInstances();
        check(
            second is { Added: 0, SelectionRepaired: false } && store.Config.Instances.Count == 1,
            "repeated auto refresh never duplicates registered instances"
        );
        // 其他启动器随后写入的版本会在下一次刷新时被发现。
        // A version written by another launcher afterwards is discovered by the
        // next refresh.
        await WriteVersion(store.Library, "1.21.1", "1.21.1");
        var third = await core.RefreshLocalInstances();
        check(
            third.Added == 1
                && store.Config.Instances.Count == 2
                && store.Config.Instances.Any(i => i.VersionId == "1.21.1"),
            "auto refresh detects versions installed after the first scan"
        );
        // 选中实例的版本文件被删除时，启动检查改选仍然可用的实例。
        // When the selected instance loses its version files, the startup check
        // switches to an instance that still exists.
        var selected = store.Config.Instances.Single(i => i.VersionId == "1.20.1");
        store.Config.SelectedInstanceId = selected.Id;
        File.Delete(firstProfile);
        check(
            core.EnsureSelectedInstance()
                && store.Config.SelectedInstanceId
                    == store.Config.Instances.Single(i => i.VersionId == "1.21.1").Id,
            "startup check replaces an instance whose version files disappeared"
        );
        // 没有可用替代时保留原记录，文件可能稍后恢复。
        // Without a usable alternative the record and the selection are kept
        // because the files may come back.
        var only = new Store(Path.Combine(root, "only-instance"));
        var missing = new Instance
        {
            Name = "Removed pack",
            ImportRoot = Path.Combine(root, "only-instance", "minecraft"),
            Directory = Path.Combine(root, "only-instance", "minecraft"),
            VersionId = "Removed pack",
        };
        only.Config.Instances.Add(missing);
        only.Config.SelectedInstanceId = missing.Id;
        using var onlyCore = new LauncherCore(only);
        check(
            !onlyCore.EnsureSelectedInstance() && only.Config.SelectedInstanceId == missing.Id,
            "startup check keeps the selected instance when no alternative exists"
        );
        // 尚未创建本地目录的实例不参与存在性判断，避免误切换。
        // Instances that do not have a local directory yet are not judged, so the
        // selection cannot be switched by accident.
        var pending = new Store(Path.Combine(root, "pending-instance"));
        var waiting = new Instance { Name = "Pending pack" };
        pending.Config.Instances.Add(waiting);
        pending.Config.SelectedInstanceId = waiting.Id;
        using var pendingCore = new LauncherCore(pending);
        check(
            !pendingCore.EnsureSelectedInstance()
                && pending.Config.SelectedInstanceId == waiting.Id,
            "startup check ignores instances without a local directory"
        );
        // 用户只移除记录、保留文件时，记下的版本目录不会被自动刷新重新加回来。
        // When the user removes a record but keeps the files, the recorded
        // version directory is not added back by the auto refresh.
        var kept = store.LocalVersionDirectory(
            store.Config.Instances.Single(i => i.VersionId == "1.21.1")
        );
        store.SetLocalVersionIgnored(kept, true);
        store.Config.Instances.RemoveAll(i => i.VersionId == "1.21.1");
        var ignored = await core.RefreshLocalInstances();
        check(
            ignored.Added == 0 && store.Config.Instances.All(i => i.VersionId != "1.21.1"),
            "auto refresh skips versions the user removed but kept on disk"
        );
        // 重新选择该目录是显式操作，被移除的版本会被重新发现。
        // Selecting the directory again is explicit, so the removed version is
        // discovered once more.
        var manual = await core.ScanLocalInstances(store.Library, includeIgnoredVersions: true);
        check(
            manual.Instances.Any(i => i.VersionId == "1.21.1"),
            "explicit directory scan rediscovers ignored versions"
        );
        Console.WriteLine(
            "PASS silent local instance refresh, idempotent rescans and startup selection checks"
        );
    }
}
