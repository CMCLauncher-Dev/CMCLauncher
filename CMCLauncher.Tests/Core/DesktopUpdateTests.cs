// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 桌面更新测试：验证启动器桌面更新流程。
//
// Desktop  update  tests:  verify  the  launcher  desktop  update  flow.
// ============================================================================

using System.IO.Compression;
using System.Text.Json.Nodes;
using CMCLauncher;

static class DesktopUpdateTests
{
    public static async Task Run(string root)
    {
        var assets = new JsonArray();
        foreach (
            var name in new[]
            {
                "CMCLauncher-Avalonia-win-x64.zip",
                "CMCLauncher-win-x64.zip",
                "CMCLauncher-Avalonia-linux-x64.tar.gz",
                "CMCLauncher-Avalonia-osx-arm64.tar.gz",
                "CMCLauncher-Avalonia-osx-x64.tar.gz",
            }
        )
            assets.Add(
                new JsonObject
                {
                    ["name"] = name,
                    ["browser_download_url"] =
                        "https://github.com/CMCLauncher-Dev/CMCLauncher/releases/download/CMCL-v2.0.0-release/"
                        + name,
                    ["size"] = 10,
                }
            );
        var json = new JsonArray(
            new JsonObject
            {
                ["draft"] = false,
                ["prerelease"] = false,
                ["tag_name"] = "CMCL-v2.0.0-release",
                ["assets"] = assets,
            }
        ).ToJsonString();
        if (
            LauncherUpdates.ParseReleases(json, false)[0].Asset?.Name != "CMCLauncher-win-x64.zip"
            || LauncherUpdates.ParseReleases(json, false, "win-x64")[0].Asset?.Name
                != "CMCLauncher-Avalonia-win-x64.zip"
            || LauncherUpdates.ParseReleases(json, false, "linux-x64")[0].Asset?.Name
                != "CMCLauncher-Avalonia-linux-x64.tar.gz"
        )
            throw new Exception("Frontend update assets were mixed.");
        foreach (var rid in new[] { "osx-arm64", "osx-x64" })
            if (
                LauncherUpdates.ParseReleases(json, false, rid)[0].Asset?.Name
                != "CMCLauncher-Avalonia-" + rid + ".tar.gz"
            )
                throw new Exception("Migrated macOS update asset was not recognized: " + rid);
        var package = Path.Combine(root, "desktop.zip");
        using (var zip = ZipFile.Open(package, ZipArchiveMode.Create))
        {
            foreach (
                var name in new[]
                {
                    DesktopUpdateInstaller.ExecutableName,
                    "CMCLauncher.Avalonia.dll",
                    "themes/custom.json",
                    "themes/Default/craft.json",
                    "settings.json",
                }
            )
            {
                using var stream = zip.CreateEntry(name).Open();
                stream.Write("fixture"u8);
            }
        }
        var stage = Path.Combine(root, "desktop-stage");
        await DesktopUpdateInstaller.Stage(package, stage, default);
        var target = Path.Combine(root, "desktop-target");
        Directory.CreateDirectory(Path.Combine(target, "themes"));
        await File.WriteAllTextAsync(Path.Combine(target, "settings.json"), "user settings");
        await File.WriteAllTextAsync(Path.Combine(target, "themes", "custom.json"), "user theme");
        DesktopUpdateInstaller.Apply(stage, target);
        if (
            await File.ReadAllTextAsync(Path.Combine(target, "settings.json")) != "user settings"
            || await File.ReadAllTextAsync(Path.Combine(target, "themes", "custom.json"))
                != "user theme"
            || await File.ReadAllTextAsync(Path.Combine(target, "CMCLauncher.Avalonia.dll"))
                != "fixture"
        )
            throw new Exception("Desktop update modified user data.");
        if (
            await File.ReadAllTextAsync(Path.Combine(target, "themes", "Default", "craft.json"))
            != "fixture"
        )
            throw new Exception("Desktop update did not refresh bundled Default themes.");
        var brokenStage = Path.Combine(root, "desktop-rollback-stage");
        Directory.CreateDirectory(brokenStage);
        await File.WriteAllTextAsync(
            Path.Combine(brokenStage, "CMCLauncher.Avalonia.dll"),
            "new runtime"
        );
        await File.WriteAllTextAsync(Path.Combine(brokenStage, "conflict.bin"), "conflict");
        Directory.CreateDirectory(Path.Combine(target, "conflict.bin"));
        try
        {
            DesktopUpdateInstaller.Apply(brokenStage, target);
            throw new Exception("Update conflict accepted.");
        }
        // Copying over a directory reports a different filesystem exception on Unix.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        if (
            await File.ReadAllTextAsync(Path.Combine(target, "CMCLauncher.Avalonia.dll"))
            != "fixture"
        )
            throw new Exception("Desktop update rollback did not restore runtime files.");
        if (
            !Directory.Exists(Path.Combine(target, "conflict.bin"))
            || await File.ReadAllTextAsync(Path.Combine(target, "settings.json")) != "user settings"
            || await File.ReadAllTextAsync(Path.Combine(target, "themes", "custom.json"))
                != "user theme"
        )
            throw new Exception("Desktop update rollback modified existing user data.");
        if (
            !DesktopUpdateInstaller.Preserve("themes/custom.json")
            || !DesktopUpdateInstaller.Preserve("locales/en_us.json")
            || DesktopUpdateInstaller.Preserve("themes/Default/craft.json")
            || DesktopUpdateInstaller.Preserve("locales/default/en_us.json")
            || !DesktopUpdateInstaller.Preserve("settings.json")
            || DesktopUpdateInstaller.Preserve("CMCLauncher.Avalonia.dll")
        )
            throw new Exception("Desktop update preservation");
        using (var zip = ZipFile.Open(package, ZipArchiveMode.Update))
            zip.GetEntry("CMCLauncher.Avalonia.dll")!.Delete();
        try
        {
            await DesktopUpdateInstaller.Stage(
                package,
                Path.Combine(root, "desktop-incomplete"),
                default
            );
        }
        catch (IOException)
        {
            Console.WriteLine("PASS frontend update isolation, staging and data preservation");
            return;
        }
        throw new Exception("Incomplete desktop update accepted.");
    }
}