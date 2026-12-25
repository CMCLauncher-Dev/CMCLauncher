// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 验证资源缓存、模组图标延迟读取和自适应下载并发的行为。
// Exercise asset caching, lazy mod icon loading and adaptive download concurrency.
// ============================================================================
using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using CMCLauncher;

static class PerformanceRegressionTests
{
    sealed class Source(byte[] data) : HttpMessageHandler
    {
        public int Calls;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken ct
        )
        {
            // 以请求次数验证缓存是否命中，避免依赖测试机器的网络速度。
            // Count requests to detect cache hits independently of network speed.
            Interlocked.Increment(ref Calls);
            return Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) }
            );
        }
    }

    public static async Task Run(string root, Action<bool, string> check)
    {
        var store = new Store(root);
        var data = RandomNumberGenerator.GetBytes(300_123);
        var hash = Convert.ToHexString(SHA1.HashData(data)).ToLowerInvariant();
        var source = new Source(data);
        using var core = new LauncherCore(store, source);
        var target = Path.Combine(root, "assets", "objects", hash[..2], hash);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var index = Path.Combine(root, "index");
        var mapped = Path.Combine(root, "mapped", "file");
        var ct = CancellationToken.None;
        await File.WriteAllBytesAsync(target, data);
        foreach (
            var (algorithm, digest) in new[]
            {
                ("sha1", SHA1.HashData(data)),
                ("sha256", SHA256.HashData(data)),
                ("sha512", SHA512.HashData(data)),
            }
        )
            check(
                await LauncherCore.MatchesDigest(
                    target,
                    Convert.ToHexString(digest),
                    algorithm,
                    ct
                ),
                "pooled multi-buffer verification " + algorithm
            );

        // 资源变更后，旧的校验记录必须失效。
        // Changes to an asset must invalidate its previous verification record.
        var cache = await AssetVerificationCache.Open(root, index, ct);
        await new LauncherCore.AssetBatch(core, root, cache).Verify(hash, data.Length, false, ct);
        cache.Map(target, mapped, hash, data.Length);
        await cache.Save(ct);
        var saved = Directory.GetFiles(Path.Combine(root, "asset-verification"), "*.json").Single();
        cache = await AssetVerificationCache.Open(root, index, ct);
        check(
            cache.Matches(new(target), hash, data.Length)
                && cache.Matches(new(mapped), hash, data.Length)
                && !cache.Matches(new(target), hash, data.Length + 1)
                && !cache.Matches(new(target), "wrong", data.Length),
            "asset and mapping stamps survive restart and bind size and hash"
        );
        var changed = File.GetLastWriteTimeUtc(target).AddMinutes(-1);
        await File.WriteAllBytesAsync(mapped, new byte[data.Length]);
        File.SetLastWriteTimeUtc(mapped, changed);
        cache.Map(target, mapped, hash, data.Length);
        check(File.ReadAllBytes(mapped).SequenceEqual(data), "changed legacy copy is replaced");

        await File.WriteAllBytesAsync(target, new byte[data.Length]);
        File.SetLastWriteTimeUtc(target, changed);
        await new LauncherCore.AssetBatch(core, root, cache).Verify(hash, data.Length, false, ct);
        check(
            source.Calls == 1
                && File.ReadAllBytes(target).SequenceEqual(data)
                && cache.Matches(new(target), hash, data.Length),
            "changed asset is verified and repaired"
        );
        var stamp = File.GetLastWriteTimeUtc(target);
        await File.WriteAllBytesAsync(target, new byte[data.Length]);
        File.SetLastWriteTimeUtc(target, stamp);
        await core.Download("https://fixture.invalid/client.jar", target, hash, size: data.Length);
        check(
            source.Calls == 2 && File.ReadAllBytes(target).SequenceEqual(data),
            "explicit full verification bypasses launch stamps"
        );

        var json = JsonNode.Parse(File.ReadAllText(saved))!;
        json[Path.GetFullPath(mapped)]!["Verified"] = DateTime.UtcNow.AddDays(-8).Ticks;
        File.WriteAllText(saved, json.ToJsonString());
        cache = await AssetVerificationCache.Open(root, index, ct);
        check(!cache.Matches(new(mapped), hash, data.Length), "expired mapping is not reused");
        File.WriteAllText(saved, "{");
        cache = await AssetVerificationCache.Open(root, index, ct);
        check(
            !cache.Matches(new(target), hash, data.Length),
            "malformed cache falls back to full verification"
        );

        var assets = new LauncherCore.AssetBatch(core, root, cache);
        try
        {
            await assets.Verify(hash + "\n", data.Length, false, ct);
            throw new Exception("Invalid asset path accepted.");
        }
        catch (InvalidDataException) { }
        var wrong = new string('0', 40);
        try
        {
            await assets.Verify(wrong, data.Length, false, ct);
            throw new Exception("Bad streamed digest accepted.");
        }
        catch (InvalidDataException) { }
        assets.CheckDirectories(ct);
        check(
            !File.Exists(Path.Combine(root, "assets", "objects", "00", wrong))
                && !Directory.EnumerateFiles(root, "*.part", SearchOption.AllDirectories).Any(),
            "invalid streamed assets are never published or left staged"
        );

        // 已禁用的 Mod 仍应提供元数据和图标。
        // Disabled mods must still provide metadata and icons.
        var disabled = Directory.CreateDirectory(Path.Combine(root, "mods.craft-disabled"));
        using (
            var zip = System.IO.Compression.ZipFile.Open(
                Path.Combine(disabled.FullName, "held.jar"),
                System.IO.Compression.ZipArchiveMode.Create
            )
        )
        {
            using (var info = new StreamWriter(zip.CreateEntry("fabric.mod.json").Open()))
                info.Write("""{"id":"held","name":"Held","version":"1","icon":"test.png"}""");
            using var icon = zip.CreateEntry("test.png").Open();
            icon.Write(data);
        }
        var mods = ContentManager.ListFiles(root, "mod");
        var resolved = await ContentInspectionCache.ResolveMods(root, mods, store.Root, ct);
        check(
            resolved.Single().Item is { File: "held.jar.disabled", Enabled: false },
            "virtualized rows preserve disabled mod identity"
        );

        check(
            resolved[0].Icon == null
                && !Directory.EnumerateFiles(root, "*.icon", SearchOption.AllDirectories).Any(),
            "metadata-only list does not extract offscreen icons"
        );
        var loaded = await ContentInspectionCache.LoadModIcon(
            root,
            resolved[0].Item,
            store.Root,
            ct
        );
        check(loaded != null && loaded.SequenceEqual(data), "visible disabled mod loads its icon");
        // 延迟提取的元数据（DeferredIcon = true）即使在图标 sidecar 被删后仍能从源文件恢复。
        // Deferred metadata entries (DeferredIcon = true) still recover icons from the source archive if the sidecar is missing.
        foreach (var sidecar in Directory.EnumerateFiles(store.Root, "*.icon", SearchOption.AllDirectories))
            File.Delete(sidecar);
        ContentInspectionCache.ClearMemory();
        var recovered = await ContentInspectionCache.GetAsync(
            Path.Combine(disabled.FullName, "held.jar"),
            "mod",
            false,
            store.Root
        );
        check(
            recovered.Icon != null && recovered.Icon.SequenceEqual(data),
            "deferred metadata entry recovers missing icon sidecar from source archive"
        );
        ContentInspectionCache.ClearIcons();
        var iconChunk = new byte[ContentInspectionCache.IconBudget / 2];
        ContentInspectionCache.RememberIcon("hot", iconChunk);
        ContentInspectionCache.RememberIcon("cold", iconChunk);
        _ = ContentInspectionCache.CachedIcon("hot");
        ContentInspectionCache.RememberIcon("new", data);
        check(
            ContentInspectionCache.CachedIcon("hot") != null
                && ContentInspectionCache.CachedIcon("cold") == null,
            "icon budget evicts the least recently used bytes"
        );
        ContentInspectionCache.ClearIcons();

        // 下载队列必须遵守并发上限并响应取消请求。
        // Download queues must respect concurrency limits and cancellation requests.
        var batch = new LauncherCore.DownloadBatch(16);
        check(
            batch.Record(true) == null && batch.Record(true) == 8,
            "two failures halve network concurrency"
        );
        for (var i = 0; i < 15; i++)
            CheckNoChange(batch);
        check(batch.Record(false) == 9, "sustained success restores one slot at a time");
        for (var i = 0; i < 8; i++)
            await batch.Enter(true, ct);
        using var cancel = new CancellationTokenSource();
        var blocked = batch.Enter(true, cancel.Token);
        check(!blocked.IsCompleted, "large transfers are bounded");
        await batch.Enter(false, ct).WaitAsync(TimeSpan.FromSeconds(2));
        cancel.Cancel();
        try
        {
            await blocked;
            throw new Exception("Cancelled waiter acquired a slot");
        }
        catch (OperationCanceledException) { }
        batch.Leave(false);
        for (var i = 0; i < 8; i++)
            batch.Leave(true);
        for (var i = 0; i < 500; i++)
            if (batch.Record(false) > 16)
                throw new Exception("Exceeded configured concurrency");
        check(
            batch.Record(true) == null && batch.Record(true) == 8,
            "recovery respects the user limit"
        );

        var throughput = new LauncherCore.DownloadBatch(16);
        for (var i = 0; i < 8; i++)
            await throughput.Enter(true, ct);
        var ninth = throughput.Enter(true, ct);
        var start = Environment.TickCount64;
        check(
            !ninth.IsCompleted && throughput.RecordLargeBytes(90_000_000, start + 3100) == 9,
            "saturated large transfers probe an additional slot"
        );
        await ninth.WaitAsync(TimeSpan.FromSeconds(2));
        var tenth = throughput.Enter(true, ct);
        check(
            throughput.RecordLargeBytes(20_000_000, start + 6200) == 8 && !tenth.IsCompleted,
            "a throughput drop retreats from the extra slot"
        );
        throughput.Leave(true);
        throughput.Leave(true);
        await tenth.WaitAsync(TimeSpan.FromSeconds(2));
        for (var i = 0; i < 8; i++)
            throughput.Leave(true);

        static void CheckNoChange(LauncherCore.DownloadBatch batch)
        {
            if (batch.Record(false) != null)
                throw new Exception("Recovered too early");
        }
    }
}
