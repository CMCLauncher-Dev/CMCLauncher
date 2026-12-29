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
        var firstInstance = store.Config.Instances.Single();
        await store.SetInstanceListHidden(firstInstance, true);
        var reopened = new Store(settings);
        using (var reopenedCore = new LauncherCore(reopened))
        {
            var hidden = reopened.Config.Instances.Single(i => i.Id == firstInstance.Id);
            var hiddenRefresh = await reopenedCore.RefreshLocalInstances();
            check(
                hidden.HiddenFromInstanceList
                    && hiddenRefresh.Added == 0
                    && File.Exists(firstProfile),
                "hiding an instance survives restart and refresh without moving its files"
            );
        }
        await store.SetInstanceListHidden(firstInstance, false);
        check(
            !new Store(settings).Config.Instances.Single().HiddenFromInstanceList,
            "showing an instance in the list persists across restart"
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
        // 删除实例会连同文件一起删除，之后的刷新不会把它重新登记回来。
        // Deleting an instance removes its files too, so a later refresh cannot
        // register it again.
        var removed = store.Config.Instances.Single(i => i.VersionId == "1.21.1");
        var removedFolder = store.LocalVersionDirectory(removed);
        store.Config.Instances.Remove(removed);
        Directory.Delete(removedFolder, true);
        var afterDelete = await core.RefreshLocalInstances();
        check(
            afterDelete.Added == 0
                && store.Config.Instances.All(i => i.VersionId != "1.21.1")
                && !Directory.Exists(removedFolder),
            "deleted instances stay deleted because their files are gone"
        );

        await WriteVersion(store.Library, "1.21.4", "1.21.4");
        var refresh = core.RefreshLocalInstances();
        var import = core.RegisterLocalInstances(store.Library, selectDefault: false);
        await Task.WhenAll(refresh, import);
        check(
            refresh.Result.Added + import.Result.Instances.Count == 1
                && new Store(settings).Config.Instances.Count(i => i.VersionId == "1.21.4") == 1,
            "overlapping automatic refresh and explicit import register a version only once"
        );

        var dependent = Path.Combine(store.Library, "versions", "dependent");
        Directory.CreateDirectory(dependent);
        await File.WriteAllTextAsync(
            Path.Combine(dependent, "dependent.json"),
            """{"id":"dependent","inheritsFrom":"1.21.1"}"""
        );
        store.Config.Instances.Add(removed);
        var beforeConfirmation = store.InspectVersionDeletion(removed);
        check(
            beforeConfirmation.Reason == VersionDeletionBlockReason.Dependency
                && store.TryConfirmVersionDeletion(removed, beforeConfirmation, out var missingFolder)
                && missingFolder == null,
            "an absent version directory only permits record removal"
        );
        await WriteVersion(store.Library, "1.21.1", "1.21.1");
        check(
            !store.TryConfirmVersionDeletion(removed, beforeConfirmation, out var restoredFolder)
                && restoredFolder == null,
            "a referenced directory restored during confirmation cannot be recycled"
        );
        var original = new Instance { Name = "Original", GameVersion = "1.20.1" };
        store.Config.Instances.Add(original);
        var originalPath = store.GameDirectory(original);
        var nextRoot = Path.Combine(root, "new-default");
        await WriteVersion(nextRoot, "new-profile", "1.21.1");
        await core.RegisterLocalInstances(nextRoot, selectDefault: true);
        await core.RegisterLocalInstances(nextRoot, selectDefault: true);
        var fromDisk = new Store(settings);
        check(
            store.GameDirectory(original) == originalPath
                && fromDisk.GameDirectory(fromDisk.Config.Instances.Single(i => i.Id == original.Id)) == originalPath
                && fromDisk.Config.Instances.Count(i => i.ImportRoot == nextRoot) == 1,
            "changing the default preserves existing paths across repeated scans and reloads"
        );
        var next = new Instance { Name = "Next", GameVersion = "1.21.1" };
        store.Config.Instances.Add(next);
        await new MinecraftDirectoryManager(store).Select(store.Library);
        check(next.StorageRoot == nextRoot && store.GameDirectory(original) == originalPath,
            "selecting a directory preserves the previous custom root");
        Console.WriteLine(
            "PASS silent local instance refresh, idempotent rescans and startup selection checks"
        );
    }
}
