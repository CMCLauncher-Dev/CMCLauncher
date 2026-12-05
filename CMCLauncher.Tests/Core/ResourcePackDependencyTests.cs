// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 资源包依赖测试：验证 CEM 模型检测与缺失依赖的区分、拒绝导入时实例保持
// 不变、已启用的受跟踪资源包与重命名 CEM Mod 满足检查、重新启用时读取
// 已保存依赖并忽略已禁用提供器，以及依赖链接仅限受支持的 HTTPS 站点。
//
// Resource pack dependency tests: verifies separation of CEM model detection
// from missing declared dependencies, that declining an import leaves the
// instance unchanged, that an enabled tracked resource pack and a renamed
// CEM mod satisfy both checks, that re-enabling reads saved dependencies
// while ignoring disabled providers, and that dependency links are
// restricted to supported HTTPS project sites.
// ============================================================================

using System.IO.Compression;
using CMCLauncher;

internal static class ResourcePackDependencyTests
{
    public static async Task RunAsync(string root, Action<bool, string> check)
    {
        Directory.CreateDirectory(root);
        var game = Path.Combine(root, "game");
        var instance = new Instance { Name = "fixture", GameVersion = "1.21.1" };
        string Archive(string name, params (string Path, string Text)[] entries)
        {
            var path = Path.Combine(root, name);
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            foreach (var (entry, text) in entries)
            {
                using var writer = new StreamWriter(zip.CreateEntry(entry).Open());
                writer.Write(text);
            }
            return path;
        }

        const string metadata = """{"pack":{"pack_format":34,"description":"fixture"}}""";
        var pack = Archive("entities.zip", ("pack.mcmeta", metadata),
            ("assets/minecraft/optifine/cem/cow.jem", "{}"));
        var basePack = Archive("base.zip", ("pack.mcmeta", metadata));
        ResourcePackDependency[] requirements = [new("Base textures", "https://modrinth.com/project/base", "base", "", [])];
        var detected = await ResourcePackDependencies.CheckAsync(game, instance, pack, declared: requirements);
        check(detected is { CustomEntityModels: true, Missing.Count: 1 } && detected.Missing[0].Name == "Base textures",
            "Resource pack warning separates missing declared packs from CEM support");
        try
        {
            await ResourcePackDependencies.ImportAsync(game, instance, pack, "entities", "v1", requirements,
                (_, _) => Task.FromResult(false), default);
            throw new Exception("Declined pack was imported.");
        }
        catch (ResourcePackInstallDeclinedException) { }
        check(!Directory.Exists(ContentManager.Folder(game, "resourcepack")), "Declining a resource pack warning leaves the instance unchanged");
        await ResourcePackDependencies.ImportAsync(game, instance, basePack, "base", "v1", [], null, default);
        await ResourcePackDependencies.ImportAsync(game, instance, pack, "entities", "v1", requirements, null, default);
        var mods = Directory.CreateDirectory(ContentManager.Folder(game, "mod")).FullName;
        var provider = Archive("renamed.jar", ("fabric.mod.json", """{"id":"entity_model_features"}"""));
        File.Copy(provider, Path.Combine(mods, "renamed.jar"));
        var installed = ContentManager.Locate(game, "resourcepack", null, "entities.zip");
        check(await ResourcePackDependencies.CheckAsync(game, instance, installed) is null,
            "Enabled tracked resource pack and renamed CEM mod satisfy both checks");
        ContentManager.Toggle(game, "resourcepack", null, "base.zip");
        ContentManager.Toggle(game, "mod", null, "renamed.jar");
        ContentManager.Toggle(game, "resourcepack", null, "entities.zip");
        installed = ContentManager.Locate(game, "resourcepack", null, "entities.zip.disabled");
        check(await ResourcePackDependencies.CheckAsync(game, instance, installed) is { Missing.Count: 1, CustomEntityModels: true },
            "Re-enabling a resource pack reads its saved dependencies and ignores disabled providers");
        check(ResourcePackDependencies.ProjectLink("https://modrinth.com/project/base") is not null &&
            ResourcePackDependencies.ProjectLink("https://modrinth.com.example.org/project/base") is null,
            "Dependency links are restricted to supported HTTPS project sites");
    }
}
