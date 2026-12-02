// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 模组包更新测试：验证模组包更新逻辑。
//
// Modpack  update  tests:  verify  modpack  update  logic.
// ============================================================================

using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using CMCLauncher;

static class ModpackUpdateTests
{
    public static async Task Run(string root)
    {
        var store = new Store(root);
        var instance = new Instance { Name = "Update fixture", GameVersion = "1.21.1" };
        store.PrepareIsolatedInstance(instance);
        store.Config.Instances.Add(instance);
        var game = store.GameDirectory(instance);
        Directory.CreateDirectory(game);
        var existing = Store.SafePath(game, "mods/unchanged.jar");
        Directory.CreateDirectory(Path.GetDirectoryName(existing)!);
        await File.WriteAllTextAsync(existing, "unchanged");
        await File.WriteAllTextAsync(Store.SafePath(game, "mods/local-only.jar"), "local mod");
        await File.WriteAllTextAsync(Store.SafePath(game, "options.txt"), "personal");
        var timestamp = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(existing, timestamp);

        string Pack(string name, Dictionary<string, string> entries, string version = "1.21.1",
            string? fabric = null, Dictionary<string, byte[]>? binaries = null)
        {
            var path = Path.Combine(root, name + ".mrpack");
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            void Put(string entry, string text)
            {
                using var output = new StreamWriter(zip.CreateEntry(entry).Open(), new UTF8Encoding(false));
                output.Write(text);
            }
            var manifest = JsonNode.Parse("""
                {"formatVersion":1,"game":"minecraft","versionId":"fixture","name":"Fixture",
                 "dependencies":{"minecraft":"1.21.1"},"files":[]}
                """)!;
            manifest["dependencies"]!["minecraft"] = version;
            if (fabric != null)
                manifest["dependencies"]!["fabric-loader"] = fabric;
            manifest["files"]!.AsArray().Add(new JsonObject
            {
                ["path"] = "mods/unchanged.jar",
                ["hashes"] = new JsonObject
                {
                    ["sha1"] = Convert.ToHexString(SHA1.HashData("unchanged"u8)),
                },
                ["fileSize"] = 9,
                ["downloads"] = new JsonArray("https://fixture.invalid/unchanged.jar"),
            });
            Put("modrinth.index.json", manifest.ToJsonString());
            foreach (var (relative, text) in entries)
                Put("overrides/" + relative, text);
            if (binaries != null)
                foreach (var (relative, bytes) in binaries)
                {
                    using var output = zip.CreateEntry("overrides/" + relative).Open();
                    output.Write(bytes);
                }
            return path;
        }

        using var core = new LauncherCore(store, new OfflineHandler());
        var service = new ModrinthService(core, store);
        var first = await service.UpdatePack(instance, Pack("first", new()
        {
            ["mods/obsolete.jar"] = "obsolete",
            ["mods/edited.jar"] = "pack original",
            ["config/example.txt"] = "old",
        }), default);
        await File.WriteAllTextAsync(Store.SafePath(game, "mods/edited.jar"), "user change");
        var second = await service.UpdatePack(instance, Pack("second", new()
        {
            ["mods/new.jar"] = "new mod",
            ["config/example.txt"] = "new",
            ["options.txt"] = "pack options",
            ["saves/world/level.dat"] = "world from update",
        }), default);
        if (first != new ModpackUpdateResult(3, 0, 0, 1) || second != new ModpackUpdateResult(1, 2, 2, 1)
            || File.GetLastWriteTimeUtc(existing) != timestamp
            || File.Exists(Store.SafePath(game, "mods/obsolete.jar"))
            || File.Exists(Store.SafePath(game, "saves/world/level.dat"))
            || File.Exists(Store.SafePath(game, "mods/edited.jar"))
            || await File.ReadAllTextAsync(Store.SafePath(game, "mods/local-only.jar")) != "local mod"
            || await File.ReadAllTextAsync(Store.SafePath(game, "config/example.txt")) != "new"
            || await File.ReadAllTextAsync(Store.SafePath(game, "options.txt")) != "pack options")
            throw new IOException("Incremental update did not distinguish changed, unchanged and personal files.");

        // Force the second file move to fail after the first replacement was applied.
        await File.WriteAllTextAsync(Store.SafePath(game, "zz-blocked"), "local file");
        try
        {
            await service.UpdatePack(instance, Pack("conflict", new()
            {
                ["config/example.txt"] = "must roll back",
                ["zz-blocked/member.txt"] = "cannot create parent",
            }), default);
            throw new InvalidOperationException("An update with a conflicting parent unexpectedly succeeded.");
        }
        catch (IOException) { }
        if (await File.ReadAllTextAsync(Store.SafePath(game, "config/example.txt")) != "new"
            || !File.Exists(Store.SafePath(game, "mods/new.jar")))
            throw new IOException("Failed modpack update changed the existing instance.");

        var storage = store.StorageDirectory(instance);
        await Store.AtomicJson(Store.SafePath(storage, "versions/1.21.2/1.21.2.json"),
            JsonNode.Parse("""{"id":"1.21.2","mainClass":"fixture.Main","libraries":[]}""")!);
        await service.UpdatePack(instance, Pack("runtime", new() { ["config/example.txt"] = "updated" }, "1.21.2"), default);
        var profilePath = Store.SafePath(game, Path.GetFileName(game) + ".json");
        var runtimeProfile = JsonNode.Parse(await File.ReadAllTextAsync(profilePath));
        if (instance.GameVersion != "1.21.2" || runtimeProfile.S("clientVersion") != "1.21.2"
            || new Store(root).Config.Instances.Single().GameVersion != "1.21.2"
            || store.GameDirectory(instance) != game)
            throw new IOException("The runtime update did not preserve instance identity and persist its new version.");
        var importedProfile = Store.SafePath(storage, "versions/external/external.json");
        await Store.AtomicJson(importedProfile, JsonNode.Parse("""{"id":"external","mainClass":"fixture.Old"}""")!);
        instance.ImportRoot = storage;
        instance.VersionId = "external";
        instance.Loader = "fabric";
        instance.LoaderVersion = "0.16.0";
        foreach (var build in new[] { "0.16.1", "0.16.2" })
        {
            var transfer = build == "0.16.2";
            instance.HasTransferredRuntime = transfer;
            if (transfer)
                await Store.AtomicJson(Store.SafePath(game, ".cmc-transfer-runtime/profile.json"),
                    JsonNode.Parse("""{"id":"transferred","mainClass":"fixture.Old"}""")!);
            await Store.AtomicJson(Store.SafePath(storage, $"profiles/fabric-1.21.2-{build}.json"),
                new JsonObject { ["id"] = "fabric-" + build, ["mainClass"] = "fixture.Fabric" });
            await service.UpdatePack(instance, Pack("fabric-" + build, new(), "1.21.2", build), default);
            var persisted = new Store(root).Config.Instances.Single();
            var current = await core.VersionFor(persisted, default);
            if (persisted.Id != instance.Id || persisted.LoaderVersion != build
                || persisted.ImportRoot != null || persisted.HasTransferredRuntime
                || store.GameDirectory(persisted) != game || current.S("mainClass") != "fixture.Fabric"
                || JsonNode.Parse(await File.ReadAllTextAsync(importedProfile)).S("mainClass") != "fixture.Old")
                throw new IOException("The updated loader was not selected for the original instance.");
        }
        byte[] ModJar(string id, string version)
        {
            using var stream = new MemoryStream();
            using (var jar = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            using (var metadata = new StreamWriter(jar.CreateEntry("fabric.mod.json").Open()))
                metadata.Write(new JsonObject { ["id"] = id, ["version"] = version }.ToJsonString());
            return stream.ToArray();
        }
        await File.WriteAllBytesAsync(Store.SafePath(game, "mods/renamed-1.jar"), ModJar("renamed", "1"));
        var disabledMod = Store.SafePath(game, "mods.craft-disabled/renamed-older.jar");
        Directory.CreateDirectory(Path.GetDirectoryName(disabledMod)!);
        await File.WriteAllBytesAsync(disabledMod, ModJar("renamed", "0"));
        var level = Store.SafePath(game, "saves/current/level.dat");
        Directory.CreateDirectory(Path.GetDirectoryName(level)!);
        await File.WriteAllTextAsync(level, "personal world");
        var resources = new[]
        {
            "resourcepacks/texture.zip", "shaderpacks/shader.zip", "datapacks/global.zip",
            "saves/current/datapacks/world.zip", "tacz/pack/guns.json",
            "kubejs/server_scripts/main.js", "config/shared.toml", "pack-settings.json",
        };
        await service.UpdatePack(instance, Pack("resources-v1", resources.ToDictionary(p => p, _ => "old"),
            "1.21.2", "0.16.2", new() { ["mods/removed.jar"] = ModJar("removed", "1") }), default);
        await File.WriteAllTextAsync(Store.SafePath(game, resources[0]), "locally edited pack resource");
        var updatedResources = resources.Skip(1).ToDictionary(p => p, _ => "new");
        updatedResources["resourcepacks/fresh.zip"] = "fresh pack";
        updatedResources["saves/current/level.dat"] = "must not overwrite";
        updatedResources["saves/missing/datapacks/world.zip"] = "no matching world";
        await service.UpdatePack(instance, Pack("resources-v2", updatedResources,
            "1.21.2", "0.16.2", new()
            {
                ["mods/renamed-2.jar"] = ModJar("renamed", "2"),
                ["mods/fresh.jar"] = ModJar("fresh", "1"),
            }), default);
        foreach (var resource in resources.Skip(1))
            if (await File.ReadAllTextAsync(Store.SafePath(game, resource)) != "new")
                throw new IOException("Incremental update missed " + resource);
        if (File.Exists(Store.SafePath(game, "mods/renamed-1.jar"))
            || File.Exists(disabledMod)
            || File.Exists(Store.SafePath(game, "mods/removed.jar"))
            || File.Exists(Store.SafePath(game, resources[0]))
            || !File.Exists(Store.SafePath(game, "mods/renamed-2.jar"))
            || !File.Exists(Store.SafePath(game, "mods/fresh.jar"))
            || !File.Exists(Store.SafePath(game, "resourcepacks/fresh.zip"))
            || Directory.Exists(Store.SafePath(game, "saves/missing"))
            || await File.ReadAllTextAsync(level) != "personal world")
            throw new IOException("Mod or resource pack lifecycle did not match the new pack.");
        Console.WriteLine("PASS incremental modpack reuse, tracked removal, personal files, rollback and runtime update");
        Console.WriteLine("PASS mod ID replacement and incremental resource packs, data packs, gun packs and KubeJS");
    }

    sealed class OfflineHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            throw new InvalidOperationException("Unexpected download " + request.RequestUri);
    }
}