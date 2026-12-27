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

        var ct = CancellationToken.None;
        var environment = new PluginEnvironment("avalonia", "windows", "x64", "1.0.5");
        var handler = new RegistryHandler();
        using var http = new HttpClient(handler);
        var index = PluginRegistry.LegacyIndex;
        var portable = new PluginStore(root, http, environment, index, Path.Combine(root, "runtime"));
        Check(portable.InstallationRoot == Path.Combine(root, "runtime", "plugins") &&
            !Directory.EnumerateFileSystemEntries(portable.InstallationRoot).Any() &&
            portable.DataDirectory("fixture") == Path.Combine(root, "PluginData", "fixture"),
            "Plugin installation follows the executable while user data follows the profile");
        var store = new PluginStore(root, http, environment, index);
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
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            {
                using (var stream = zip.CreateEntry("plugin.json").Open())
                    JsonSerializer.Serialize(stream, value, PluginRegistry.Json);
                using (var writer = new StreamWriter(zip.CreateEntry("assets/icon.svg").Open()))
                    writer.Write("<svg xmlns=\"http://www.w3.org/2000/svg\"/>");
                zip.CreateEntryFromFile(assembly, "Fixture.dll");
                zip.CreateEntryFromFile(Path.Combine(AppContext.BaseDirectory, "CMCLauncher.PluginFixtureDependency.dll"),
                    "dependencies/CMCLauncher.PluginFixtureDependency.dll");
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
        Check(handler.ConditionalRequests == 2, "Plugin Registry ETag conditional requests");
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
        var legacyConfig = Path.Combine(store.InstallDirectory(installed), "config.json");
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
        var nextStore = new PluginStore(root, http, environment, index);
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
        var removed = new PluginStore(root, http, environment, index);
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
        var corrupt = new PluginStore(root, http, environment);
        Check(corrupt.ReadError is not null && corrupt.Installed.Count == 0, "Corrupt plugin installation record fails closed");

        // 即使测试目录可写，Linux 发行包也不能在共享目录里创建插件、缓存或索引。
        // Linux packages must leave the shared directory untouched even when the test runner can write there.
        var linux = environment with { Platform = "linux" };
        var linuxPayload = Bundle(manifest with { EntryPoints = [entry with { Platforms = ["linux"] }] });
        var linuxPackage = Package(linuxPayload) with { Platforms = ["linux"], Url = new Uri("https://example.test/linux.zip") };
        handler.Payload[linuxPackage.Url] = linuxPayload;
        var linuxRelease = release with { Packages = [linuxPackage] };
        foreach (var distribution in new[] { "package", "appimage" })
        {
            var program = Directory.CreateDirectory(Path.Combine(root, distribution, "app")).FullName;
            await File.WriteAllTextAsync(Path.Combine(program, "cmclauncher-distribution"), distribution, ct);
            var profile = Path.Combine(root, distribution, "profile");
            var packaged = new PluginStore(profile, http, linux, index, program);
            await packaged.InstallAsync(detail with { Versions = [linuxRelease] }, linuxRelease, null, ct);
            var reopened = new PluginStore(profile, http, linux, index, program);
            var otherUser = new PluginStore(Path.Combine(root, distribution, "other"), http, linux, index, program);
            Check(reopened.InstallationRoot == Path.Combine(profile, "plugins") &&
                File.Exists(Path.Combine(reopened.InstallDirectory(reopened.Installed.Single()), entry.Assembly)) &&
                otherUser.Installed.Count == 0 && !Directory.Exists(Path.Combine(program, "plugins")),
                $"Linux {distribution} installs and reopens plugins per user without writing to the application directory");
        }

        // Linux 普通用户还需覆盖目录存在但不可写的情况，结束后恢复测试目录权限。
        // Exercise an existing read-only directory as an unprivileged Linux user and restore its mode afterward.
        if (OperatingSystem.IsLinux() && Environment.UserName != "root")
        {
            var program = Path.Combine(root, "readonly-app");
            var directory = Directory.CreateDirectory(Path.Combine(program, "plugins")).FullName;
            var mode = File.GetUnixFileMode(directory);
            try
            {
                File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserExecute);
                var profile = Path.Combine(root, "readonly-profile");
                var readOnly = new PluginStore(profile, http, linux, index, program);
                await readOnly.InstallAsync(detail with { Versions = [linuxRelease] }, linuxRelease, null, ct);
                Check(readOnly.InstallationRoot == Path.Combine(profile, "plugins") &&
                    File.Exists(Path.Combine(profile, "plugins", "index.json")) &&
                    !Directory.EnumerateFileSystemEntries(directory).Any(),
                    "Linux installs to the profile when an existing portable plugin directory is read-only");
            }
            finally
            {
                File.SetUnixFileMode(directory, mode);
            }
        }

        // 用同名文件阻止创建目录，在管理员和普通用户下都能稳定覆盖回退路径。
        // Block directory creation with a file so fallback is exercised even by elevated test runners.
        var blockedProgram = Directory.CreateDirectory(Path.Combine(root, "blocked")).FullName;
        await File.WriteAllTextAsync(Path.Combine(blockedProgram, "plugins"), "keep", ct);
        var direct = new PluginStore(Path.Combine(root, "direct"), http, environment, programDirectory: blockedProgram);
        Check(direct.InstallationRoot == Path.Combine(root, "direct", "plugins") &&
            File.ReadAllText(Path.Combine(blockedProgram, "plugins")) == "keep",
            "An unavailable portable plugin directory falls back to the profile without replacing files");
        var revision = new string('a', 40);
        var pinned = new Uri(PluginRegistry.OfficialIndex.AbsoluteUri.Replace("/main/", $"/{revision}/"));
        var directDll = await File.ReadAllBytesAsync(assembly);
        handler.Json(PluginRegistry.OfficialRevision, new { sha = revision });
        var directMetadata = "FixturePlugin/Avalonia/info.json";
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
        handler.Payload[new Uri(pinned, "FixturePlugin/Avalonia/src/CHANGELOG.md")] = "Direct fixture changes"u8.ToArray();
        handler.Payload[new Uri(pinned, "FixturePlugin/Avalonia/" + entry.Assembly)] = directDll;
        var hashes = new Uri(pinned, "official-sha512.json");
        var digest = Convert.ToHexString(SHA512.HashData(directDll)).ToLowerInvariant();
        handler.Json(hashes, new { fixture = digest });
        var fastHandler = new RegistryHandler();
        fastHandler.Json(PluginRegistry.DesktopCatalog, new
        {
            index = new DirectIndex(1, [new("fixture", manifest.Name, manifest.Category, manifest.Description,
                directInfo.Version, directMetadata)]),
            details = new { fixture = new { info = directInfo with { Author = "CMCLauncher-Dev" }, changelog = "Quick" } },
            officialHashes = new { fixture = digest }
        });
        using var fastHttp = new HttpClient(fastHandler);
        var fast = new PluginStore(Path.Combine(root, "fast"), fastHttp, environment);
        var listed = (await fast.Registry.ReadAsync(ct)).Plugins.Single();
        Check(listed.IsOfficial && fastHandler.Requests == 1, "Desktop catalog needs one request and no DLL downloads");
        var fastRelease = listed.Versions.Single();
        var fastUrl = fastRelease.Packages.Single().Url;
        var altered = directDll.ToArray();
        altered[0] ^= 1;
        var staging = Path.Combine(root, "fast", "plugins", ".staging");
        foreach (var bad in new[] { altered, directDll[..^1], directDll.Append((byte)0).ToArray() })
        {
            fastHandler.Payload[fastUrl] = bad;
            await RejectAsync<PluginIntegrityException>(() => fast.InstallAsync(listed, fastRelease, null, ct));
            Check(fast.Installed.Count == 0 && !Directory.EnumerateFileSystemEntries(staging).Any(),
                "Rejected direct DLL leaves no installation or staged files");
        }
        fastHandler.Payload[fastUrl] = directDll;
        await fast.InstallAsync(listed, fastRelease, null, ct);
        Check(await fast.IsOfficialAsync(fast.Installed.Single()), "Bundled metadata verifies the downloaded DLL");
        using (var cancelDownload = new CancellationTokenSource())
        {
            await RejectAsync<OperationCanceledException>(() =>
                fast.InstallAsync(listed, fastRelease, new CancelOnProgress(cancelDownload), cancelDownload.Token));
            Check(!Directory.EnumerateFileSystemEntries(staging).Any() &&
                await fast.IsOfficialAsync(fast.Installed.Single()),
                "Canceling a download removes the partial DLL and preserves the installed copy");
        }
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
        Check(!plainDetail.IsOfficial && !await plain.IsOfficialAsync(plain.Installed.Single()), "Different author stays community");
        handler.Json(new Uri(pinned, directMetadata), directInfo with { Author = "CMCLauncher-Dev" });
        var official = (await direct.Registry.ReadAsync(ct)).Plugins.Single();
        Check(official.IsOfficial, "Official author and DLL match");
        await direct.InstallAsync(official, official.Versions.Single(), null, ct);
        Check(await direct.IsOfficialAsync(direct.Installed.Single()), "Installed DLL matches");
        var localDll = Path.Combine(direct.InstallDirectory(direct.Installed.Single()), entry.Assembly);
        await File.WriteAllBytesAsync(localDll, [0], ct);
        Check(!await direct.IsOfficialAsync(direct.Installed.Single()), "Modified local DLL loses badge");
        await File.WriteAllBytesAsync(localDll, directDll, ct);
        handler.Json(hashes, new { fixture = new string('0', 128) });
        Check(!(await direct.Registry.ReadAsync(ct)).Plugins.Single().IsOfficial &&
            !await direct.IsOfficialAsync(direct.Installed.Single()), "Wrong hash stays community");
        handler.Json(hashes, new { fixture = digest });
        handler.Payload[new Uri(pinned, "FixturePlugin/Avalonia/" + entry.Assembly)] = directDll;
        handler.Json(new Uri(pinned, directMetadata), directInfo with
        {
            Download = directInfo.Download with { Size = directDll.Length + 123 }
        });
        Check(!(await direct.Registry.ReadAsync(ct)).Plugins.Single().IsOfficial,
            "Sha512 list refusing oversized declared package size stays community");
        handler.Payload[new Uri(pinned, "FixturePlugin/Avalonia/" + entry.Assembly)] =
            directDll.Concat(new byte[] { 1 }).ToArray();
        handler.Json(new Uri(pinned, directMetadata), directInfo with
        {
            Download = directInfo.Download with { Size = directDll.Length }
        });
        Check(!(await direct.Registry.ReadAsync(ct)).Plugins.Single().IsOfficial,
            "Sha512 list refusing payload above declared package size stays community");
        handler.Payload[new Uri(pinned, "FixturePlugin/Avalonia/" + entry.Assembly)] = directDll;
        handler.Json(new Uri(pinned, directMetadata), directInfo with
        {
            Download = directInfo.Download with { Size = 256L * 1024 * 1024 + 1 }
        });
        Check(!(await direct.Registry.ReadAsync(ct)).Plugins.Single().IsOfficial,
            "Sha512 list refusing package above the 256MB ceiling stays community");
        handler.Json(new Uri(pinned, directMetadata), directInfo);
        await direct.ChangeAsync("fixture", _ => null);
        handler.Payload[hashes] = "{"u8.ToArray();
        Check(!(await direct.Registry.ReadAsync(ct)).Plugins.Single().IsOfficial, "Broken list stays community");
        handler.Json(new Uri(pinned, directMetadata), directInfo);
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
        var upgraded = new PluginStore(Path.Combine(root, "direct"), http, environment,
            programDirectory: Path.Combine(root, "app"));
        Check(upgraded.InstallDirectory(upgraded.Installed.Single()) == directPath,
            "Previously indexed plugins remain available after separating the program and profile directories");
        Check(direct.InstallDirectory(direct.Installed.Single()) == directPath &&
            Directory.GetFiles(directPath).Select(Path.GetFileName).ToHashSet().SetEquals([entry.Assembly, "config.json", "info.json"]) &&
            File.Exists(Path.Combine(root, "direct", "plugins", "index.json")),
            "Direct install places config.json and info.json beside the DLL");
        // 官方仓库的版本查询 API 不可达且无缓存时，注册表应回退到 main 分支
        // 直连，而不是让整个插件市场不可用。
        // When the revision query API is unreachable and nothing is cached,
        // the registry falls back to the live main branch so the whole market
        // keeps working.
        var fallbackHandler = new RegistryHandler();
        fallbackHandler.Failing.Add(PluginRegistry.OfficialRevision);
        using var fallbackHttp = new HttpClient(fallbackHandler);
        var fallbackIndex = PluginRegistry.OfficialIndex;
        fallbackHandler.Json(fallbackIndex, new DirectIndex(1, [new("fixture", manifest.Name, manifest.Category,
            manifest.Description, "2.0.0-alpha.1", "FixturePlugin/info.json")]));
        var fallbackInfo = directInfo with { Author = PluginRegistry.OfficialAuthor };
        fallbackHandler.Json(new Uri(fallbackIndex, "FixturePlugin/info.json"), fallbackInfo);
        fallbackHandler.Json(new Uri(fallbackIndex, "official-sha512.json"), new { fixture = digest });
        fallbackHandler.Payload[new Uri(fallbackIndex, "FixturePlugin/src/CHANGELOG.md")] = "Direct fixture changes"u8.ToArray();
        fallbackHandler.Payload[new Uri(fallbackIndex, "FixturePlugin/" + entry.Assembly)] = directDll;
        var fallbackStore = new PluginStore(Path.Combine(root, "fallback"), fallbackHttp, environment);
        var fallbackDetail = (await fallbackStore.Registry.ReadAsync(ct)).Plugins.Single();
        Check(fallbackDetail.IsOfficial && fallbackDetail.Versions[0].Packages[0].Url.AbsolutePath.Contains("/main/plugins/"),
            "Official catalog falls back to the live main branch when the commit API is unreachable");

        // 镜像回退：raw CDN 被阻断时，自动切到 jsDelivr CDN 读取官方索引；
        // 镜像与 GitHub 仓库同一 ref（固定 SHA）的内容一致，SHA-512
        // 校验与官方徽标判定继续生效。
        // Mirror fallback: when the raw CDN is unreachable, the registry
        // automatically reads the official index from the jsDelivr CDN; the
        // mirror serves the same ref (pinned SHA) as the GitHub repository,
        // so SHA-512 verification and the official badge stay intact.
        var mirrorHandler = new RegistryHandler();
        using var mirrorHttp = new HttpClient(mirrorHandler);
        mirrorHandler.Json(PluginRegistry.OfficialRevision, new { sha = revision });
        var mirrorPinned = new Uri(PluginRegistry.OfficialIndex.AbsoluteUri.Replace("/main/", $"/{revision}/"));
        mirrorHandler.Failing.Add(mirrorPinned);
        var mirrorIndex = PluginRegistry.ToJsDelivrMirror(mirrorPinned);
        Check(mirrorIndex.AbsoluteUri.StartsWith($"https://cdn.jsdelivr.net/gh/") && mirrorIndex.AbsoluteUri.Contains(revision),
            "Official mirror maps the pinned raw URL to the jsDelivr CDN");
        mirrorHandler.Json(mirrorIndex, new DirectIndex(1, [new("fixture", manifest.Name, manifest.Category,
            manifest.Description, "2.0.0-alpha.1", "FixturePlugin/info.json")]));
        mirrorHandler.Json(new Uri(mirrorIndex, "FixturePlugin/info.json"), fallbackInfo);
        mirrorHandler.Json(new Uri(mirrorIndex, "official-sha512.json"), new { fixture = digest });
        mirrorHandler.Payload[new Uri(mirrorIndex, "FixturePlugin/src/CHANGELOG.md")] = "Direct fixture changes"u8.ToArray();
        mirrorHandler.Payload[new Uri(mirrorIndex, "FixturePlugin/" + entry.Assembly)] = directDll;
        var mirrorStore = new PluginStore(Path.Combine(root, "mirror"), mirrorHttp, environment);
        var mirrorDetail = (await mirrorStore.Registry.ReadAsync(ct)).Plugins.Single();
        Check(mirrorDetail.IsOfficial && mirrorDetail.Versions[0].Packages[0].Url.AbsoluteUri.StartsWith("https://cdn.jsdelivr.net/gh/") &&
            mirrorDetail.Versions[0].Packages[0].Url.AbsoluteUri.Contains(revision),
            "Official catalog falls back to the jsDelivr mirror when the raw CDN is unreachable");
        // 验证旧宿主接口可发现新增的可选能力。 Verify optional capabilities are available through the original host interface.
        Action? queued = null;
        CMCLauncher.Plugin.IPluginHost host = new PluginHostContext(direct.Installed.Single(), direct,
            () => "en_us", () => "light", () => { }, _ => { }, (_, _, _) => ValueTask.FromResult(true),
            () => false, action => { queued = action; return true; });
        Check(host is CMCLauncher.Plugin.IPluginPlatform platform && platform.UiFramework == "avalonia" &&
            platform.ApiVersion == "0.1" && platform.ProcessArchitecture == "x64" && platform.OperatingSystem == "windows",
            "Plugin host exposes platform identifiers");
        var pluginConfig = (CMCLauncher.Plugin.IPluginConfiguration)host;
        var directConfig = Path.Combine(directPath, "config.json");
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
        var previousConfig = Path.Combine(direct.InstallDirectory(stagedPlugin.Previous!), "config.json");
        Check(pluginConfig.ConfigurationFilePath == previousConfig &&
            File.ReadAllText(directConfig) == """{"theme":"dark"}""",
            "A staged update copies preferences and the previous version points to its own config");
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
        var reopenedStore = new PluginStore(Path.Combine(root, "direct"), http, environment, programDirectory: blockedProgram);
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

    private sealed class CancelOnProgress(CancellationTokenSource cancellation) : IProgress<long>
    {
        public void Report(long value) => cancellation.Cancel();
    }

    private sealed class RegistryHandler : HttpMessageHandler
    {
        public readonly Dictionary<Uri, byte[]> Payload = new();
        public readonly HashSet<Uri> Failing = new();
        public bool Offline;
        public int ConditionalRequests;
        public int Requests;
        public void Json<T>(Uri uri, T value) => Payload[uri] = JsonSerializer.SerializeToUtf8Bytes(value, PluginRegistry.Json);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Requests);
            if (request.RequestUri == PluginRegistry.DesktopCatalog && !Payload.ContainsKey(request.RequestUri))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            if (Offline || Failing.Contains(request.RequestUri!))
                throw new HttpRequestException("Test network outage");
            if (!Payload.TryGetValue(request.RequestUri!, out var bytes))
                throw new KeyNotFoundException($"missing {request.RequestUri}");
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