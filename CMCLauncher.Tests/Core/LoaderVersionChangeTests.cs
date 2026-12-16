// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 检查更换加载器和游戏版本时的配置持久化、失败恢复与存档保留。
// Test persistence, recovery and world preservation when switching loaders or game versions.
// ============================================================================
using System.Text.Json.Nodes;
using CMCLauncher;

static class LoaderVersionChangeTests
{
    public static async Task Run(string root, Action<bool, string> check)
    {
        var store = new Store(root);
        using var core = new LauncherCore(store, new Offline());
        foreach (var (loader, previous, build, version, coordinate) in new[]
        {
            ("fabric", "0.16.0", "0.16.1", "0.16.1", ""),
            ("forge", "52.0.0", "1.21.1-52.0.1", "52.0.1", "net.minecraftforge:forge:1.21.1-52.0.1"),
            ("neoforge", "21.1.1", "21.1.2", "21.1.2", "net.neoforged:neoforge:21.1.2"),
        })
        {
            var instance = new Instance { Name = loader, GameVersion = "1.21.1", Loader = loader, LoaderVersion = previous };
            store.PrepareIsolatedInstance(instance);
            store.Config.Instances.Add(instance);
            var game = store.GameDirectory(instance);
            var storage = store.StorageDirectory(instance);
            var profilePath = Store.SafePath(game, $"{Path.GetFileName(game)}.json");
            var old = new JsonObject { ["mainClass"] = "fixture.Old" };
            await Store.AtomicJson(profilePath, old);
            await Store.AtomicJson(Store.SafePath(storage, "versions/1.21.1/1.21.1.json"),
                new JsonObject { ["id"] = "1.21.1", ["mainClass"] = "fixture.Vanilla", ["libraries"] = new JsonArray() });
            var profileId = $"fixture-{loader}-{version}";
            var loaderProfile = new JsonObject
            {
                ["id"] = profileId,
                ["inheritsFrom"] = "1.21.1",
                ["mainClass"] = "fixture.New",
                ["libraries"] = new JsonArray(),
            };
            if (coordinate.Length > 0)
                loaderProfile["libraries"]!.AsArray().Add(new JsonObject
                {
                    ["name"] = coordinate,
                    ["rules"] = new JsonArray(new JsonObject { ["action"] = "disallow" }),
                });
            await Store.AtomicJson(Store.SafePath(storage, loader == "fabric"
                ? $"profiles/fabric-1.21.1-{version}.json"
                : $"versions/{profileId}/{profileId}.json"), loaderProfile);

            var mod = Store.SafePath(game, "mods/keep.jar");
            Directory.CreateDirectory(Path.GetDirectoryName(mod)!);
            await File.WriteAllTextAsync(mod, "my mod");
            var save = Store.SafePath(game, "saves/keep/level.dat");
            Directory.CreateDirectory(Path.GetDirectoryName(save)!);
            await File.WriteAllTextAsync(save, "my world");
            var options = Store.SafePath(game, "options.txt");
            await File.WriteAllTextAsync(options, "personal");
            await store.Save();

            if (loader == "fabric")
            {
                var settings = Path.Combine(root, "settings.json");
                // 临时用同名目录阻止写入配置，验证保存失败时内存状态和版本文件都能恢复。
                // Block the settings write with a directory of the same name to test rollback of both memory and disk state.
                var settingsBackup = settings + ".fixture";
                File.Move(settings, settingsBackup);
                Directory.CreateDirectory(settings);
                try
                {
                    try
                    {
                        await core.ChangeInstanceRuntime(instance, instance.GameVersion, loader, build, default);
                        throw new InvalidOperationException("A loader change unexpectedly saved to a directory.");
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
                finally
                {
                    Directory.Delete(settings);
                    File.Move(settingsBackup, settings);
                }
                check(instance.LoaderVersion == previous
                    && JsonNode.Parse(await File.ReadAllTextAsync(profilePath))?["mainClass"]?.GetValue<string>() == "fixture.Old"
                    && new Store(root).Config.Instances.Single().LoaderVersion == previous,
                    "failed loader persistence restores the original configuration and isolated profile");
            }

            await core.ChangeInstanceRuntime(instance, instance.GameVersion, loader, build, default);
            var persisted = new Store(root).Config.Instances.Single(item => item.Id == instance.Id);
            var resolved = await core.VersionFor(persisted, default);
            check(persisted.LoaderVersion == version && persisted.GameVersion == "1.21.1" && persisted.Loader == loader
                && store.GameDirectory(persisted) == game && resolved["mainClass"]?.GetValue<string>() == "fixture.New"
                && await File.ReadAllTextAsync(mod) == "my mod" && await File.ReadAllTextAsync(save) == "my world"
                && await File.ReadAllTextAsync(options) == "personal", $"{loader} loader changes in place without changing game data");

            if (loader == "fabric")
            {
                const string newVersion = "1.21.2";
                await Store.AtomicJson(Store.SafePath(storage, $"versions/{newVersion}/{newVersion}.json"),
                    new JsonObject { ["id"] = newVersion, ["mainClass"] = "fixture.NewVanilla", ["libraries"] = new JsonArray() });
                await core.ChangeInstanceRuntime(instance, newVersion, "vanilla", "", default);
                persisted = new Store(root).Config.Instances.Single(item => item.Id == instance.Id);
                resolved = await core.VersionFor(persisted, default);
                check(persisted.GameVersion == newVersion && persisted.Loader == "vanilla"
                    && persisted.LoaderVersion == null && persisted.VersionId == null
                    && store.GameDirectory(persisted) == game && resolved.S("mainClass") == "fixture.NewVanilla"
                    && await File.ReadAllTextAsync(mod) == "my mod" && await File.ReadAllTextAsync(save) == "my world",
                    "Minecraft and loader family can change together while preserving the instance");

                await core.ChangeInstanceRuntime(instance, "1.21.1", "fabric", build, default);
                check(instance.GameVersion == "1.21.1" && instance.Loader == "fabric"
                    && (await core.VersionFor(instance, default)).S("mainClass") == "fixture.New",
                    "a vanilla instance can return to its previous Minecraft version and loader");
            }
        }
    }

    sealed class Offline : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            throw new InvalidOperationException($"Unexpected network request: {request.RequestUri}");
    }
}
