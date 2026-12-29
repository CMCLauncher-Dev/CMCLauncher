// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// MOD 安装测试：使用模拟的 Modrinth API 与本地文件，验证 MOD 安装、
// 依赖复用、依赖升级替换、更新回收以及提交失败回滚等场景的正确性。
//
// Mod installation tests: uses a mocked Modrinth API and local files to
// verify the correctness of mod installation, dependency reuse, dependency
// upgrade replacement, update recycling, and rollback on commit failure.
// ============================================================================

using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using CMCLauncher;
using CMCLauncher.Platform;

internal static class ModInstallationTests
{
    public static async Task Run(string root, Action<bool, string> check)
    {
        var store = new Store(root);
        var instance = new Instance { GameVersion = "1.21.1", Loader = "fabric" };
        var game = store.GameDirectory(instance);
        var mods = ContentManager.Folder(game, "mod");
        var versions = new Dictionary<string, JsonObject>();
        var jars = new Dictionary<string, byte[]>();
        var requests = new List<string>();
        var trash = new TestTrash(Path.Combine(root, "trash"));
        var previous = LauncherPlatform.Current;

        void AddVersion(string project, string versionId, string number, string filename,
            string? dependency = null, string? pin = null, string? minimum = null)
        {
            using var bytes = new MemoryStream();
            using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
            using (var writer = new StreamWriter(zip.CreateEntry("fabric.mod.json").Open()))
            {
                var metadata = new JsonObject { ["id"] = project, ["version"] = number };
                if (minimum != null)
                    metadata["depends"] = new JsonObject { [dependency!] = minimum };
                writer.Write(metadata.ToJsonString());
            }
            var jar = bytes.ToArray();
            jars[versionId] = jar;
            versions[versionId] = new JsonObject
            {
                ["id"] = versionId,
                ["project_id"] = project,
                ["version_number"] = number,
                ["version_type"] = "release",
                ["game_versions"] = new JsonArray("1.21.1"),
                ["loaders"] = new JsonArray("fabric"),
                ["dependencies"] = dependency == null ? new JsonArray() : new JsonArray(new JsonObject
                {
                    ["project_id"] = dependency,
                    ["version_id"] = pin,
                    ["dependency_type"] = "required",
                }),
                ["files"] = new JsonArray(new JsonObject
                {
                    ["filename"] = filename,
                    ["url"] = "https://example.com/" + versionId,
                    ["size"] = jar.Length,
                    ["hashes"] = new JsonObject { ["sha1"] = Convert.ToHexString(SHA1.HashData(jar)).ToLowerInvariant() },
                }),
            };
        }

        AddVersion("library", "library1", "1.0.0", "library.jar");
        AddVersion("library", "library2", "2.0.0", "library.jar");
        AddVersion("plain", "plain1", "1.0.0", "plain.jar", "library");
        AddVersion("required", "required1", "1.0.0", "required.jar", "library", minimum: ">=2.0.0");
        AddVersion("older", "older1", "1.0.0", "older.jar", "library", "library1");
        AddVersion("required", "required2", "2.0.0", "required-new.jar", "library", "library2");
        AddVersion("required", "required3", "3.0.0", "failed.jar");
        using var core = new LauncherCore(store, new Handler(request =>
        {
            var uri = request.RequestUri!;
            lock (requests)
                requests.Add(uri.AbsolutePath);
            var id = uri.Segments[^1];
            if (uri.AbsolutePath == "/v2/project/library/version")
                return new StringContent(new JsonArray(versions["library2"].DeepClone()).ToJsonString());
            if (uri.Host == "api.modrinth.com")
                return new StringContent(versions[id].ToJsonString());
            return new ByteArrayContent(id == "required3" ? new byte[jars[id].Length] : jars[id]);
        }));
        var service = new ModrinthService(core, store);
        var ct = CancellationToken.None;
        LauncherPlatform.Current = trash;
        try
        {
            await service.InstallMod(instance, "library", ct, selectedVersionId: "library1");
            requests.Clear();
            await service.InstallMod(instance, "plain", ct, selectedVersionId: "plain1");
            check(!requests.Any(path => path.Contains("library", StringComparison.Ordinal)),
                "an installed dependency without a higher requirement is reused without fetching it");

            await service.InstallMod(instance, "required", ct, selectedVersionId: "required1");
            check(File.ReadAllBytes(Path.Combine(mods, "library.jar")).SequenceEqual(jars["library2"])
                && File.ReadAllBytes(Path.Combine(trash.Directory, "library.jar")).SequenceEqual(jars["library1"]),
                "a higher required dependency replaces the old JAR even when the filename is unchanged");

            requests.Clear();
            await service.InstallMod(instance, "older", ct, selectedVersionId: "older1");
            check(!requests.Contains("/library1") && File.ReadAllBytes(Path.Combine(mods, "library.jar")).SequenceEqual(jars["library2"]),
                "a newer installed dependency is kept when an older version is specified");

            await service.UpdateMod(instance, "required.jar", "required", "required2", ct);
            check(File.Exists(Path.Combine(mods, "required-new.jar"))
                && !File.Exists(Path.Combine(mods, "required.jar"))
                && File.Exists(Path.Combine(trash.Directory, "required.jar"))
                && !Directory.Exists(Path.Combine(game, "mod-backups"))
                && File.Exists(Path.Combine(mods, "plain.jar")),
                "updating recycles only the replaced mod and preserves other files");
            try
            {
                await service.UpdateMod(instance, "required-new.jar", "required", "required3", ct);
                throw new InvalidOperationException("A corrupt update was accepted.");
            }
            catch (InvalidDataException)
            {
                check(File.Exists(Path.Combine(mods, "required-new.jar"))
                    && !File.Exists(Path.Combine(trash.Directory, "required-new.jar"))
                    && !Directory.EnumerateDirectories(game, ".mod-update-*").Any(),
                    "a failed update leaves the working mod in place and does not recycle it");
            }

            // 让三个主项目请求互相等待，确保各任务都在首次提交前读到同一份旧清单。
            // Make every root request wait for the others. All three installs must
            // have read the same old index before any of them can commit.
            var projects = new[] { "alpha", "beta", "gamma" };
            AddVersion("shared", "shared1", "1.0.0", "shared.jar");
            foreach (var id in projects)
                AddVersion(id, id + "1", "1.0.0", id + ".jar", "shared", "shared1");
            using var parallelCore = new LauncherCore(store, new ParallelHandler(versions, jars, projects.Length));
            var parallel = new ModrinthService(parallelCore, store);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await Task.WhenAll(projects.Select(id =>
                parallel.InstallMod(instance, id, timeout.Token, selectedVersionId: id + "1")));
            var index = await ModrinthService.ReadModRecords(Path.Combine(game, ".craft-mods-native.json"), ct);
            check(projects.Append("shared").Append("plain").All(id =>
                index.Count(row => row.S("project") == id) == 1 && File.Exists(Path.Combine(mods, id + ".jar"))),
                "Three simultaneous installs preserve existing records and commit their shared dependency once");

            AddVersion("left", "left1", "1.0.0", "collision.jar");
            AddVersion("right", "right1", "1.0.0", "collision.jar");
            using var conflictCore = new LauncherCore(store, new ParallelHandler(versions, jars, 2));
            var conflict = new ModrinthService(conflictCore, store);
            async Task<string?> Race(string project)
            {
                try
                {
                    await conflict.InstallMod(instance, project, timeout.Token, selectedVersionId: project + "1");
                    return project;
                }
                catch (IOException) { return null; }
            }
            var winners = await Task.WhenAll(Race("left"), Race("right"));
            var winner = winners.Single(id => id != null);
            var afterRace = await ModrinthService.ReadModRecords(Path.Combine(game, ".craft-mods-native.json"), ct);
            check(afterRace.Count == index.Count + 1
                && afterRace.Single(row => row.S("file") == "collision.jar").S("project") == winner
                && File.ReadAllBytes(Path.Combine(mods, "collision.jar")).SequenceEqual(jars[winner + "1"]),
                "Concurrent projects with the same filename retain one intact JAR and its matching record");

            var current = Path.Combine(mods, "required-new.jar");
            var occupied = Path.Combine(mods, "plain.jar");
            var staged = Path.Combine(root, "staged.jar");
            await File.WriteAllTextAsync(staged, "replacement");
            try
            {
                await ModFileTransaction.Commit(game, [(staged, occupied)], [current], new JsonArray(),
                    ct, ModFileTransaction.Recycle);
                throw new InvalidOperationException("A conflicting target was overwritten.");
            }
            catch (IOException)
            {
                check(File.Exists(current) && File.ReadAllBytes(occupied).SequenceEqual(jars["plain1"])
                    && !Directory.EnumerateDirectories(game, ".mod-rollback-*").Any(),
                    "a file collision during commit restores the previous mod without touching the conflicting file");
            }
        }
        finally
        {
            LauncherPlatform.Current = previous;
        }
    }

    sealed class ParallelHandler(Dictionary<string, JsonObject> versions, Dictionary<string, byte[]> jars,
        int count) : HttpMessageHandler
    {
        readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int remaining = count;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri!;
            var id = uri.Segments[^1];
            if (uri.Host == "api.modrinth.com" && id != "shared1")
            {
                if (Interlocked.Decrement(ref remaining) == 0)
                    ready.TrySetResult();
                await ready.Task.WaitAsync(ct);
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = uri.Host == "api.modrinth.com"
                    ? new StringContent(versions[id].ToJsonString()) : new ByteArrayContent(jars[id])
            };
        }
    }

    sealed class Handler(Func<HttpRequestMessage, HttpContent> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = respond(request) });
    }

    sealed class TestTrash(string directory) : LauncherPlatform
    {
        public string Directory { get; } = directory;

        public override Task MoveToTrash(string path)
        {
            System.IO.Directory.CreateDirectory(Directory);
            File.Move(path, Path.Combine(Directory, Path.GetFileName(path)));
            return Task.CompletedTask;
        }
    }
}
