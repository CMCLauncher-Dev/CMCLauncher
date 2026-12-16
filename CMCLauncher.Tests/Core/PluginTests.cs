// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 插件测试：验证插件加载与运行时行为。
//
// Plugin  tests:  verify  plugin  loading  and  runtime  behavior.
// ============================================================================

using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using CMCLauncher.Plugins;

internal static class PluginTests
{
    public static async Task RunAsync(string root)
    {
        static void Check(bool condition, string name)
        {
            if (!condition)
                throw new Exception(name);
            Console.WriteLine("PASS " + name);
        }

        static async Task RejectAsync<T>(Func<Task> action) where T : Exception
        {
            try { await action(); }
            catch (T) { return; }
            throw new Exception($"Expected {typeof(T).Name}");
        }

        Check(new SemVersion("1.0.0-alpha.2").CompareTo(new("1.0.0-alpha.10")) < 0 &&
            new SemVersion("1.0.0+build").CompareTo(new("1.0.0")) == 0 &&
            new SemVersion("1.0.0").CompareTo(new("1.0.0-rc.1")) > 0, "Plugin SemVer precedence");
        await RejectAsync<FormatException>(() => Task.FromResult(new SemVersion("1.0.0-01")));

        // 跨语言测试使用临时根公钥，验证 Python 签名与宿主验签的一致性。
        // Use a temporary root to check that Python signatures verify in the host.
        if (Environment.GetEnvironmentVariable("CPTS_VECTORS") is { } vectors)
        {
            var trust = new Cpts(Path.Combine(root, "interop"), File.ReadAllText(Path.Combine(vectors, "anchor.txt")));
            Cpts.Bundle Read(int n) => JsonSerializer.Deserialize<Cpts.Bundle>(
                File.ReadAllBytes(Path.Combine(vectors, n + ".json")), PluginRegistry.Json)!;
            var initial = Read(1);
            trust.Accept(initial);
            foreach (var item in trust.Read<DirectIndex>("index.json").Plugins)
            {
                var info = trust.Read<DirectPluginInfo>(item.Metadata);
                Check(trust.Describe(info, item.Metadata).StartsWith("Official Plugin"), "CPTS Python signature " + item.Id);
                var target = Directory.CreateDirectory(Path.Combine(root, "interop", item.Id)).FullName;
                var source = Path.GetDirectoryName(Path.Combine(vectors, "plugins", item.Metadata))!;
                File.WriteAllBytes(Path.Combine(target, "plugin.json"), trust.Document(item.Metadata));
                foreach (var name in new[] { "plugin.sig", info.Download.Path })
                    File.Copy(Path.Combine(source, name), Path.Combine(target, name));
                string? pin = null;
                byte[] Verify() => trust.CheckDirectory(target, info.Id, info.Version, info.Download.Path,
                    pin, capture: value => pin ??= value);
                Verify();
                var extra = Path.Combine(target, "extra.dll");
                File.WriteAllText(extra, "extra");
                await RejectAsync<InvalidDataException>(() => Task.FromResult(Verify()));
                File.Delete(extra);
                File.AppendAllText(Path.Combine(target, info.Download.Path), "tampered");
                await RejectAsync<InvalidDataException>(() => Task.FromResult(Verify()));
            }
            var first = trust.Read<DirectIndex>("index.json").Plugins.First();
            trust.Accept(Read(2));
            Check(trust.Describe(trust.Read<DirectPluginInfo>(first.Metadata), first.Metadata) == "",
                "CPTS publisher revocation");
            await RejectAsync<InvalidDataException>(() => Task.Run(() => trust.Accept(initial)));
            Check(true, "CPTS rollback rejected");
        }

        if (!OperatingSystem.IsWindows())
        {
            var physical = Directory.CreateDirectory(Path.Combine(root, "physical")).FullName;
            var alias = Directory.CreateSymbolicLink(Path.Combine(root, "alias"), physical).FullName;
            var launcherPath = Directory.CreateDirectory(Path.Combine(alias, "launcher")).FullName;
            var package = Directory.CreateDirectory(Path.Combine(launcherPath, "plugins", "fixture")).FullName;
            File.WriteAllText(Path.Combine(package, "plugin.json"), "{}");
            var policy = new Cpts(Path.Combine(launcherPath, "cache"), launcherRoot: launcherPath);
            byte[] ReadPackage(string path) => policy.CheckDirectory(path, "fixture", "1.0.0", "plugin.json");
            Check(ReadPackage(package).Length == 2, "System symlinks above the launcher root are allowed");
            var linked = Directory.CreateSymbolicLink(Path.Combine(launcherPath, "linked"), Path.GetDirectoryName(package)!);
            await RejectAsync<InvalidDataException>(() => Task.FromResult(ReadPackage(Path.Combine(linked.FullName, "fixture"))));
            File.CreateSymbolicLink(Path.Combine(package, "extra"), Path.Combine(package, "plugin.json"));
            await RejectAsync<InvalidDataException>(() => Task.FromResult(ReadPackage(package)));
            Check(true, "CPTS rejects linked ancestors inside the launcher and links in the package");
        }

        var ct = CancellationToken.None;
        var environment = new PluginEnvironment("avalonia", "windows", "x64", "1.0.5");
        var handler = new RegistryHandler();
        using var http = new HttpClient(handler);
        var index = PluginRegistry.LegacyIndex;
        var store = new PluginStore(root, http, environment, index, handler.Anchor);
        var plugins = new PluginSummary("fixture", "Fixture", "Tests", "Integration fixture",
            "utilities", "assets/icon.svg", "plugins/fixture.json", false);
        handler.Json(index, new PluginIndex(1, DateTimeOffset.UtcNow, [plugins]));
        var packageUrl = new Uri("https://example.test/fixture.zip");
        var entry = new PluginEntry("avalonia", ["windows"], ["x64"], "Fixture.dll", "PluginFixture.Entry");
        var manifest = new PluginManifest(1, "fixture", "Fixture", "Tests", "Integration fixture",
            "utilities", "1.0.0", "0.1", "1.0.5", null, false, "assets/icon.svg", "MIT", [entry], []);
        var assembly = Path.Combine(AppContext.BaseDirectory, "CMCLauncher.PluginFixture.dll");
        byte[] Bundle(PluginManifest value)
        {
            using var buffer = new MemoryStream();
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Update, leaveOpen: true))
            {
                using (var stream = zip.CreateEntry("plugin.json").Open())
                    JsonSerializer.Serialize(stream, value, PluginRegistry.Json);
                using (var writer = new StreamWriter(zip.CreateEntry("assets/icon.svg").Open()))
                    writer.Write("<svg xmlns=\"http://www.w3.org/2000/svg\"/>");
                zip.CreateEntryFromFile(assembly, "Fixture.dll");
                zip.CreateEntryFromFile(Path.Combine(AppContext.BaseDirectory, "CMCLauncher.PluginFixtureDependency.dll"),
                    "dependencies/CMCLauncher.PluginFixtureDependency.dll");
                var inventory = zip.Entries.ToDictionary(x => x.FullName, x => {
                    using var input = x.Open();
                    return Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant();
                });
                using var sig = zip.CreateEntry("plugin.sig").Open();
                JsonSerializer.Serialize(sig, handler.SignPackage(value.Id, value.Version, inventory), PluginRegistry.Json);
            }
            return buffer.ToArray();
        }

        var payload = Bundle(manifest);
        PluginPackage Package(byte[] bytes) => new("avalonia", ["windows"], ["x64"], packageUrl,
            Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), bytes.Length);
        var release = new PluginRelease("1.0.0", "0.1", "1.0.5", null, false, "stable", DateTimeOffset.UtcNow,
            false, false, null, "Initial version", [Package(payload)], []);
        var alpha = release with { Version = "2.0.0-alpha.1", Channel = "alpha" };
        var preview = alpha with { Version = "2.0.0-alpha.2", Preview = true };
        var detail = new PluginDetails(1, "fixture", "Fixture", "Tests", "Integration fixture", "utilities",
            "assets/icon.svg", "MIT", false, false, new() { ["stable"] = "1.0.0", ["beta"] = null, ["alpha"] = alpha.Version },
            [preview, alpha, release]);
        var metadata = new Uri(index, "plugins/fixture.json");
        handler.Json(metadata, detail);
        handler.Payload[packageUrl] = payload;
        var snapshot = await store.Registry.ReadAsync(ct);
        Check(!snapshot.Offline && snapshot.Plugins.Single().Id == "fixture", "Plugin Registry schema v1");
        Check(environment.Select(detail, "stable") == release && environment.Select(detail, "alpha") == alpha &&
            (environment with { Framework = "winui" }).Select(detail, "alpha") is null,
            "Plugin channel, platform and UI compatibility");
        await store.Registry.ReadAsync(ct);
        Check(handler.ConditionalRequests == 1, "Plugin Registry ETag conditional requests");
        handler.Offline = true;
        Check((await store.Registry.ReadAsync(ct)).Offline, "Plugin Registry network fallback");
        handler.Offline = false;

        var market = new PluginMarket<object>(store, plugin => new PluginHostContext(plugin, store,
            () => "en_us", () => "light", () => { }, _ => { }, (_, _, _) => ValueTask.FromResult(true)));
        handler.Payload[packageUrl] = (byte[])payload.Clone();
        handler.Payload[packageUrl][0] ^= 1;
        await RejectAsync<InvalidDataException>(() => market.InstallAsync(detail, release, null, ct));
        Check(store.Installed.Count == 0, "Plugin SHA256 rejects modified download");
        handler.Payload[packageUrl] = payload;
        using (var canceled = new CancellationTokenSource())
        {
            var cancelAfterFirstRead = new DownloadProgress(_ => canceled.Cancel());
            await RejectAsync<OperationCanceledException>(() =>
                market.InstallAsync(detail, release, cancelAfterFirstRead, canceled.Token));
        }
        Check(store.Installed.Count == 0, "Plugin download cancellation leaves no installation");
        var mismatch = Bundle(manifest with { Author = "Wrong" });
        handler.Payload[packageUrl] = mismatch;
        var wrong = release with { Packages = [Package(mismatch)] };
        await RejectAsync<InvalidDataException>(() => market.InstallAsync(detail with { Versions = [wrong] }, wrong, null, ct));
        Check(store.Installed.Count == 0, "Plugin manifest must match Registry");

        handler.Payload[packageUrl] = payload;
        await market.RefreshAsync(ct);
        await market.InstallAsync(detail, release, null, ct);
        var installed = store.Installed.Single();
        Check((await store.VerifyInstalledAsync(installed)).Contains("Official Plugin"), "CPTS installed status");
        var signaturePath = Path.Combine(store.InstallDirectory(installed), "plugin.sig");
        var originalSignature = File.ReadAllBytes(signaturePath);
        var signature = JsonSerializer.Deserialize<Cpts.Envelope>(originalSignature, PluginRegistry.Json)!;
        File.WriteAllBytes(signaturePath, JsonSerializer.SerializeToUtf8Bytes(signature with {
            Signature = Convert.ToBase64String(new byte[384]) }, PluginRegistry.Json));
        Check((await store.VerifyInstalledAsync(installed)) == "", "CPTS invalid signature status");
        await using (var unbadged = await market.OpenAsync(installed.Manifest.Id, ct))
            Check(unbadged.Control != null, "Invalid certification does not block loading");
        File.Delete(signaturePath);
        await using (var unsigned = await market.OpenAsync(installed.Manifest.Id, ct))
            Check(unsigned.Control != null, "Unsigned plugins load without a badge");
        File.WriteAllBytes(signaturePath, originalSignature);
        handler.Withdrawn = true;
        await market.RefreshAsync(ct);
        Check(await store.VerifyInstalledAsync(installed) == "", "Withdrawn badge disappears");
        await using (var withdrawn = await market.OpenAsync(installed.Manifest.Id, ct))
            Check(withdrawn.Control != null, "Withdrawal does not block loading");
        handler.Withdrawn = false;
        await market.RefreshAsync(ct);
        var legacyConfig = store.ConfigurationFilePath(installed);
        File.Delete(legacyConfig); // Simulate an installed plugin from an older host.
        await using (var lease = await market.OpenAsync(installed.Manifest.Id, ct))
            Check(lease.Control?.ToString() == "Fixture page", "Plugin DLL uses the shared API and isolated dependency state");
        Check(File.ReadAllText(legacyConfig) == "{}", "Existing plugin receives config.json on open");
        await File.WriteAllTextAsync(legacyConfig, """{"keep":"legacy"}""", ct);
        var log = Path.Combine(store.DataDirectory("fixture"), "lifecycle.txt");
        Check(File.ReadAllLines(log).TakeLast(8).SequenceEqual(new[]
            {
                "initialize", "enable", "create", "enter", "leave", "dispose-page", "disable", "dispose",
            }), "Plugin lifecycle hooks run in order");

        var cumulative = release with
        {
            Version = "1.3.0",
            Changelog = "# Changelog\n\n## [v1.3.0] - latest\n- newest\n\n" +
                "## 1.2.0\n- skipped stable\n\n```text\n# 0.4.0\nexample\n```\n\n" +
                "## 1.0.0\n- already installed\n\n## 0.9.0\n- old",
        };
        var intermediate = release with { Version = "1.1.0", Changelog = "Intermediate release notes" };
        var releaseDetail = detail with { Versions = [release, intermediate, cumulative] };
        var changes = PluginChangelog.ForRelease(releaseDetail, cumulative, "1.0.0");
        Check(changes.Contains("newest") && changes.Contains("skipped stable") &&
            changes.Contains("Intermediate release notes") && changes.Contains("example") &&
            !changes.Contains("already installed") && !changes.Contains("- old"),
            "Plugin changelog shows only releases newer than the installed version through the update");
        Check(!PluginChangelog.ForRelease(releaseDetail, cumulative, null).Contains("skipped stable") &&
            PluginChangelog.ForRelease(releaseDetail, intermediate, "1.3.0") == intermediate.Changelog,
            "Plugin changelog shows target notes for installs and rollbacks");

        var brokenPayload = Bundle(manifest with { Version = "1.1.0" });
        var broken = release with { Version = "1.1.0", Packages = [Package(brokenPayload)] };
        var updated = detail with { Versions = [release, broken] };
        handler.Json(metadata, updated);
        handler.Payload[packageUrl] = brokenPayload;
        await market.InstallAsync(updated, broken, null, ct);
        Check(market.NeedsRestart("fixture"), "Loaded plugin update is deferred");
        Check(market.Tools.Single().Manifest.Version == "1.0.0",
            "A pending plugin update keeps the current version visible in the toolbox");
        await using (var previousPage = await market.OpenAsync("fixture", ct))
            Check(previousPage.Control?.ToString() == "Fixture page" && store.Installed.Single().Previous is not null,
                "Opening the current plugin does not activate or discard a staged update");
        var nextStore = new PluginStore(root, http, environment, index, handler.Anchor);
        var restart = new PluginMarket<object>(nextStore, plugin => new PluginHostContext(plugin, nextStore,
            () => "en_us", () => "light", () => { }, _ => { }, (_, _, _) => ValueTask.FromResult(true)));
        await restart.InitializeAsync(ct);
        Check(nextStore.Installed.Single().Manifest.Version == "1.0.0" &&
            File.ReadAllText(legacyConfig) == """{"keep":"legacy"}""",
            "Failed plugin update rolls back the DLL and preserves the configuration");
        market = restart;
        store = nextStore;
        installed = store.Installed.Single();

        var blocked = release with { Blocked = true, BlockReason = "Test block" };
        handler.Json(index, new PluginIndex(1, DateTimeOffset.UtcNow, []));
        handler.Json(metadata, detail with { Versions = [blocked], Delisted = true });
        await market.RefreshAsync(ct);
        await RejectAsync<InvalidOperationException>(() => market.OpenAsync("fixture", ct));
        Check(!market.Tools.Any() && market.Catalog.Single().Delisted, "Blocked installed plugin remains excluded after delisting");
        handler.Json(index, new PluginIndex(1, DateTimeOffset.UtcNow, [plugins]));
        handler.Json(metadata, detail);
        await market.RefreshAsync(ct);
        await market.SetEnabledAsync(installed, false, ct);
        await RejectAsync<InvalidOperationException>(() => market.OpenAsync("fixture", ct));

        var existing = Environment.GetEnvironmentVariable("CMCLAUNCHER_DISABLE_PLUGINS");
        try
        {
            Environment.SetEnvironmentVariable("CMCLAUNCHER_DISABLE_PLUGINS", "1");
            await market.SetEnabledAsync(installed, true, ct);
            Check(store.SafeMode && !market.Tools.Any(), "Plugin safe mode suppresses tool entries");
            await RejectAsync<InvalidOperationException>(() => market.OpenAsync("fixture", ct));
        }
        finally { Environment.SetEnvironmentVariable("CMCLAUNCHER_DISABLE_PLUGINS", existing); }
        await market.RemoveAsync(installed, ct);
        var removed = new PluginStore(root, http, environment, index, handler.Anchor);
        await new PluginMarket<object>(removed, _ => throw new Exception()).InitializeAsync(ct);
        Check(removed.Installed.Count == 0 && File.Exists(log), "Plugin uninstall preserves data");

        var badZip = Path.Combine(root, "bad.zip");
        using (var zip = ZipFile.Open(badZip, ZipArchiveMode.Create))
            zip.CreateEntry("../escape.txt");
        await RejectAsync<InvalidDataException>(() => PluginStore.ExtractAsync(badZip, root, ct));
        Check(!File.Exists(Path.Combine(Path.GetDirectoryName(root)!, "escape.txt")), "Plugin ZIP traversal rejected");
        var linkedZip = Path.Combine(root, "linked.zip");
        using (var zip = ZipFile.Open(linkedZip, ZipArchiveMode.Create))
            zip.CreateEntry("link").ExternalAttributes = unchecked((int)0xa0000000);
        await RejectAsync<InvalidDataException>(() => PluginStore.ExtractAsync(linkedZip, root, ct));
        Check(!File.Exists(Path.Combine(root, "link")), "Plugin ZIP links rejected");

        await File.WriteAllTextAsync(Path.Combine(root, "plugins", "index.json"), "{bad}");
        var corrupt = new PluginStore(root, http, environment, null, handler.Anchor);
        Check(corrupt.ReadError is not null && corrupt.Installed.Count == 0, "Corrupt plugin installation record fails closed");

        var direct = new PluginStore(Path.Combine(root, "direct"), http, environment, null, handler.Anchor);
        var revision = new string('a', 40);
        var pinned = new Uri(PluginRegistry.OfficialIndex.AbsoluteUri.Replace("/main/", $"/{revision}/"));
        var directDll = await File.ReadAllBytesAsync(assembly);
        handler.Json(PluginRegistry.OfficialRevision, new { sha = revision });
        var directMetadata = "FixturePlugin/info.json";
        handler.Json(pinned, new DirectIndex(1, [new("fixture", manifest.Name, manifest.Category, manifest.Description,
            "2.0.0-alpha.1", directMetadata)]));
        var directInfo = new DirectPluginInfo(1, "fixture", manifest.Name, manifest.Author, manifest.Description, manifest.Category,
            "2.0.0-alpha.1", "0.1", "1.0.5", null, true, manifest.Icon, manifest.License, [entry], [])
        {
            Channel = "alpha", Changelog = "src/CHANGELOG.md", LicenseFile = "src/LICENSE",
            Localizations = new() { ["zh-CN"] = new("测试插件", "测试说明"), ["ja-JP"] = new("テスト", null) },
            Logo = new("font", "★", null, null),
            Download = new("dll", entry.Assembly, Convert.ToHexString(SHA256.HashData(directDll)).ToLowerInvariant(), directDll.Length)
        };
        handler.Json(new Uri(pinned, directMetadata), directInfo);
        handler.Payload[new Uri(pinned, "FixturePlugin/src/CHANGELOG.md")] = "Direct fixture changes"u8.ToArray();
        handler.Payload[new Uri(pinned, "FixturePlugin/" + entry.Assembly)] = directDll;
        handler.NoSnapshot = true;
        var plain = new PluginStore(Path.Combine(root, "plain"), http, environment);
        var links = new PluginMarket<object>(plain, _ => throw new InvalidOperationException());
        Check(CMCLauncher.LauncherLink.TryParse("cmclauncher://plugin/install/fixture", out var installLink),
            "Website install link parses");
        var pluginId = installLink!.Target;
        handler.Json(new Uri(pinned, directMetadata), directInfo with { Delisted = true });
        await RejectAsync<InvalidOperationException>(() => links.ResolveInstallLinkAsync(pluginId, false, ct));
        handler.Json(new Uri(pinned, directMetadata), directInfo);
        await RejectAsync<InvalidOperationException>(() => links.ResolveInstallLinkAsync("missing", true, ct));
        var (plainDetail, linkedRelease) = await links.ResolveInstallLinkAsync(pluginId, false, ct);
        Check(plain.Installed.Count == 0 && linkedRelease.Channel == "alpha",
            "Resolving an install URL does not install before confirmation");
        await plain.InstallAsync(plainDetail, linkedRelease, null, ct);
        await RejectAsync<InvalidOperationException>(() => links.ResolveInstallLinkAsync(pluginId, false, ct));
        Check(true, "Plugin link blocks missing, delisted and duplicate installations");
        Check(plainDetail.TrustLabel == "" && (await plain.VerifyInstalledAsync(plain.Installed.Single())) == "",
            "Market without CPTS snapshot installs without a badge");
        handler.NoSnapshot = false;
        var directDetail = (await direct.Registry.ReadAsync(ct)).Plugins.Single();
        var directRelease = environment.Select(directDetail, "alpha")!;
        Check(directDetail.NameFor("zh_cn") == "测试插件" &&
            directDetail.DescriptionFor("ja_jp") == manifest.Description && directDetail.Logo?.Glyph == "★",
            "Direct catalog resolves per-field locale fallback and font logos");
        var catalogMarket = new PluginMarket<object>(direct, _ => throw new InvalidOperationException());
        catalogMarket.Query = "测试说明";
        Check(catalogMarket.Matches(directDetail, "zh_cn") && environment.Select(directDetail, "all") == directRelease,
            "Plugin category All and channel All support localized discovery");
        catalogMarket.Category = "other";
        Check(!catalogMarket.Matches(directDetail, "zh_cn"), "Plugin market filters by category");
        Check(environment.Select(directDetail, "stable") is null && directRelease.Packages[0].Url.AbsolutePath.Contains(revision),
            "Direct plugin preview requires its channel and pins the DLL to the index commit");
        await direct.InstallAsync(directDetail, directRelease, null, ct);
        var directPath = Path.Combine(root, "direct", "plugins", "FixturePlugin");
        Check(direct.InstallDirectory(direct.Installed.Single()) == directPath &&
            Directory.GetFiles(directPath).Select(Path.GetFileName).ToHashSet().SetEquals([entry.Assembly, "plugin.json", "plugin.sig"]) &&
            File.Exists(Path.Combine(root, "direct", "plugins", "index.json")),
            "Direct install places plugin.json and plugin.sig beside the DLL");
        // 验证旧宿主接口可发现新增的可选能力。 Verify optional capabilities are available through the original host interface.
        Action? queued = null;
        CMCLauncher.Plugin.IPluginHost host = new PluginHostContext(direct.Installed.Single(), direct,
            () => "en_us", () => "light", () => { }, _ => { }, (_, _, _) => ValueTask.FromResult(true),
            () => false, action => { queued = action; return true; });
        Check(host is CMCLauncher.Plugin.IPluginPlatform platform && platform.UiFramework == "avalonia" &&
            platform.ApiVersion == "0.1" && platform.ProcessArchitecture == "x64" && platform.OperatingSystem == "windows",
            "Plugin host exposes platform identifiers");
        var pluginConfig = (CMCLauncher.Plugin.IPluginConfiguration)host;
        var directConfig = direct.ConfigurationFilePath(direct.Installed.Single());
        Check(pluginConfig.ConfigurationFilePath == directConfig && File.ReadAllText(directConfig) == "{}",
            "Plugin configuration interface exposes its initialized local JSON file");
        await File.WriteAllTextAsync(directConfig, """{"theme":"dark"}""", ct);
        var storage = (CMCLauncher.Plugin.IPluginStorage)host;
        Check(Directory.Exists(storage.ConfigurationDirectory) && Directory.Exists(storage.CacheDirectory) &&
            Path.GetDirectoryName(storage.CacheDirectory) == host.DataDirectory,
            "Plugin host provides scoped configuration and cache directories");
        ((CMCLauncher.Plugin.IPluginLogger)host).WriteLog(CMCLauncher.Plugin.PluginLogLevel.Warning, "fixture warning");
        Check(File.ReadAllText(Path.Combine(host.DataDirectory, "logs", "plugin.log")).Contains("[Warning] fixture warning"),
            "Plugin host records log severity");
        var dispatcher = (CMCLauncher.Plugin.IPluginUiDispatcher)host;
        var dispatched = false;
        var work = dispatcher.InvokeOnUiThreadAsync(() => dispatched = true);
        Check(!dispatched && queued is not null, "Plugin UI work waits for the host queue");
        queued!();
        await work;
        using var canceledDispatch = new CancellationTokenSource();
        var canceledWork = dispatcher.InvokeOnUiThreadAsync(() => dispatched = false, canceledDispatch.Token);
        canceledDispatch.Cancel();
        queued!();
        await RejectAsync<OperationCanceledException>(() => canceledWork.AsTask());
        Check(dispatched, "Canceled plugin UI work does not execute");
        // 用宿主模拟验证桌面能力的返回值。 Verify desktop capability results with a simulated host.
        var launcher = new CMCLauncher.Store(Path.Combine(root, "desktop-host"));
        var instance = new CMCLauncher.Instance { Name = "Fixture instance", GameVersion = "1.21.1", Loader = "fabric" };
        launcher.Config.Instances.Add(instance);
        launcher.Config.SelectedInstanceId = instance.Id;
        string? copied = null;
        var savePath = Path.Combine(root, "diagnosis.txt");
        (string Name, string Extension)? pickerArguments = null;
        var desktopHost = new PluginHostContext(direct.Installed.Single(), direct,
            () => "en_us", () => "light", () => { }, _ => { }, (_, _, _) => ValueTask.FromResult(true),
            hasUiThreadAccess: () => true, copyText: text => { copied = text; return Task.CompletedTask; },
            pickFile: () => Task.FromResult<string?>(null), launcherStore: launcher,
            pickSaveFile: (name, extension) =>
            {
                pickerArguments = (name, extension);
                return Task.FromResult<string?>(savePath);
            });
        await ((CMCLauncher.Plugin.IPluginClipboard)desktopHost).CopyTextAsync("插件 test");
        Check(copied == "插件 test", "Plugin clipboard preserves Unicode text");
        Check(await ((CMCLauncher.Plugin.IPluginFilePicker)desktopHost).PickFileAsync() is null,
            "Plugin file picker returns null when dismissed");
        var savePicker = (CMCLauncher.Plugin.IPluginSaveFilePicker)desktopHost;
        Check(await savePicker.PickSaveFileAsync("diagnosis.txt", ".txt") == savePath &&
            pickerArguments == ("diagnosis.txt", ".txt") && !File.Exists(savePath),
            "Plugin save picker returns the approved path without writing content");
        await RejectAsync<ArgumentException>(() => savePicker.PickSaveFileAsync("../diagnosis.txt", ".txt").AsTask());
        await RejectAsync<ArgumentException>(() => savePicker.PickSaveFileAsync("diagnosis.txt", "txt").AsTask());

        var gameLogs = (CMCLauncher.Plugin.IPluginGameLogs)desktopHost;
        Check(await gameLogs.ReadLatestGameLogAsync(instance.Id) is null &&
            await gameLogs.ReadLatestGameLogAsync("unknown") is null,
            "Plugin game logs return null for a missing log or instance");
        var logDirectory = Directory.CreateDirectory(Path.Combine(launcher.GameDirectory(instance), "logs"));
        await File.WriteAllTextAsync(Path.Combine(logDirectory.FullName, "latest.log"),
            "accessToken=private-test-credential\nfinal evidence");
        var gameTail = await gameLogs.ReadLatestGameLogAsync(instance.Id, 32);
        Check(gameTail is { Length: <= 32 } && gameTail.Contains("[REDACTED]") &&
            gameTail.EndsWith("final evidence") && !gameTail.Contains("credential"),
            "Plugin game log limits the redacted tail");
        await RejectAsync<ArgumentOutOfRangeException>(() => gameLogs.ReadLatestGameLogAsync(instance.Id, 32_001).AsTask());
        var summary = (await ((CMCLauncher.Plugin.IPluginInstances)desktopHost).GetInstancesAsync()).Single();
        instance.Name = "Changed after snapshot";
        Check(summary.Id == instance.Id && summary.Name == "Fixture instance" && summary.IsSelected &&
            summary.GameVersion == "1.21.1" && summary.Loader == "fabric", "Plugin instance snapshots are detached from mutable settings");
        var nextVersion = "2.0.0-alpha.2";
        handler.Json(pinned, new DirectIndex(1, [new("fixture", manifest.Name, manifest.Category, manifest.Description,
            nextVersion, directMetadata)]));
        handler.Json(new Uri(pinned, directMetadata), directInfo with { Version = nextVersion });
        var updateDetail = (await direct.Registry.ReadAsync(ct)).Plugins.Single();
        await direct.InstallAsync(updateDetail, environment.Select(updateDetail, "alpha")!, null, ct);
        Check((await direct.ReadManifestAsync(directPath, ct)).Version == nextVersion &&
            direct.Installed.Single().Previous is { Archived: true }, "Direct updates retain the previous DLL outside the active directory");
        var stagedPlugin = direct.Installed.Single();
        var previousConfig = direct.ConfigurationFilePath(stagedPlugin.Previous!);
        Check(pluginConfig.ConfigurationFilePath == previousConfig &&
            File.ReadAllText(directConfig) == """{"theme":"dark"}""",
            "Versions share configuration outside signed files");
        await File.WriteAllTextAsync(previousConfig, """{"theme":"light"}""", ct);
        await direct.PrepareConfigurationAsync(stagedPlugin, ct);
        Check(File.ReadAllText(directConfig) == """{"theme":"light"}""",
            "Activation picks up settings changed while restart was pending");
        await direct.ChangeAsync("fixture", current => current.Previous, ct);
        Check((await direct.ReadManifestAsync(directPath, ct)).Version == directInfo.Version &&
            direct.Installed.Single().Previous is null, "Direct rollback restores the original info.json and DLL");
        Check(pluginConfig.ConfigurationFilePath == directConfig &&
            File.ReadAllText(directConfig) == """{"theme":"light"}""",
            "Rollback restores the previous version and its config");
        var toolbox = new PluginMarket<object>(direct, _ => throw new InvalidOperationException("Toolbox enumeration must not load plugins"));
        Check(toolbox.Tools.Single().Manifest.Id == "fixture", "Installed direct preview appears in the toolbox on the stable market channel");
        var reopenedStore = new PluginStore(Path.Combine(root, "direct"), http, environment, null, handler.Anchor);
        var reopenedToolbox = new PluginMarket<object>(reopenedStore, _ => throw new InvalidOperationException("Toolbox enumeration must not load plugins"));
        Check(reopenedToolbox.Tools.Single().Manifest.Id == "fixture", "Installed direct preview appears in the toolbox after restart");
        await reopenedToolbox.SetEnabledAsync(reopenedStore.Installed.Single(), false, ct);
        Check(!reopenedToolbox.Tools.Any(), "Disabled direct preview is removed from the toolbox");
        var userData = Directory.CreateDirectory(reopenedStore.DataDirectory("fixture")).FullName;
        await reopenedToolbox.RemoveAsync(reopenedStore.Installed.Single(), ct);
        Check(!Directory.Exists(directPath) && Directory.Exists(userData) && reopenedStore.Installed.Count == 0,
            "Removing a direct plugin clears its installation and preserves user data");
    }

    private sealed class DownloadProgress(Action<long> update) : IProgress<long>
    {
        public void Report(long value) => update(value);
    }

    private sealed class RegistryHandler : HttpMessageHandler
    {
        private readonly RSA root = RSA.Create(3072), registry = RSA.Create(3072), publisher = RSA.Create(3072);
        public string Anchor => Convert.ToBase64String(root.ExportSubjectPublicKeyInfo());
        private int sequence;
        private static Cpts.Envelope Sign(RSA key, string kid, string kind, object payload)
        {
            var body = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(payload, PluginRegistry.Json));
            var message = System.Text.Encoding.ASCII.GetBytes($"CPTS1/{kind}/{kid}/{body}");
            return new(kid, body, Convert.ToBase64String(key.SignData(message, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)));
        }

        public Cpts.Envelope SignPackage(string id, string version, Dictionary<string,string> inventory) =>
            Sign(publisher, "fixture", "plugin", new Cpts.Inventory(id, version, inventory));

        private void Publish(Uri uri)
        {
            var direct = uri.AbsolutePath.EndsWith("/plugins/cpts.json");
            var metadata = direct ? "FixturePlugin/info.json" : "plugins/fixture.json";
            var documents = new[] { "index.json", metadata }.ToDictionary(x => x, x => Convert.ToBase64String(Payload[new Uri(uri,x)]));
            var packages = new Dictionary<string,Cpts.Envelope>();
            if (direct)
            {
                var bytes = Payload[new Uri(uri, metadata)];
                var info = JsonSerializer.Deserialize<DirectPluginInfo>(bytes, PluginRegistry.Json)!;
                packages.Add(info.Id, SignPackage(info.Id, info.Version, new() {
                    ["plugin.json"] = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
                    [info.Download.Path] = info.Download.Sha256 }));
            }
            Json(uri, new Cpts.Bundle(
                Sign(root, "root", "keys", new Cpts.Keys(1, DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeSeconds(), new() {
                    ["registry-test"] = Convert.ToBase64String(registry.ExportSubjectPublicKeyInfo()),
                    ["fixture"] = Convert.ToBase64String(publisher.ExportSubjectPublicKeyInfo()) })),
                Sign(root, "root", "publishers", new Cpts.Publishers(1, new() { ["fixture"] = new("Test", "official", ["fixture"]) })),
                Sign(root, "root", "revocations", new Cpts.Revocations(1, [], Withdrawn ? ["Test"] : [], [])),
                Sign(registry, "registry-test", "index", new Cpts.Index(1, ++sequence, documents, packages))));
        }

        public readonly Dictionary<Uri, byte[]> Payload = new();
        public bool Offline, NoSnapshot, Withdrawn;
        public int ConditionalRequests;
        public void Json<T>(Uri uri, T value) => Payload[uri] = JsonSerializer.SerializeToUtf8Bytes(value, PluginRegistry.Json);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Offline)
                throw new HttpRequestException("Test network outage");
            if (request.RequestUri!.AbsolutePath.EndsWith("/cpts.json"))
            {
                if (NoSnapshot) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
                Publish(request.RequestUri);
            }
            var bytes = Payload[request.RequestUri!];
            var hash = $"\"{Convert.ToHexString(SHA256.HashData(bytes))}\"";
            if (request.Headers.IfNoneMatch.Any())
            {
                ConditionalRequests++;
                if (request.Headers.IfNoneMatch.Any(tag => tag.Tag == hash))
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotModified));
            }
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
            response.Headers.ETag = new(hash);
            return Task.FromResult(response);
        }
    }
}