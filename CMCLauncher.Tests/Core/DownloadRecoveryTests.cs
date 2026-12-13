// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 下载恢复测试：验证下载中断后的恢复逻辑。
//
// Download  recovery  tests:  verify  download  recovery  logic  after 
// interruption.
// ============================================================================

using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using CMCLauncher;

static class DownloadRecoveryTests
{
    public static async Task Run(string root)
    {
        AdaptiveLimits();
        await SegmentedDownloads(Path.Combine(root, "segments"));
        await HostBudget(Path.Combine(root, "host-budget"));
        var store = new Store(root);
        store.Config.Settings.GameDownloadSource = "mirror";
        var payload = Encoding.UTF8.GetBytes("complete");
        var sha1 = Convert.ToHexString(SHA1.HashData(payload));
        await PackCdnFallback(store, root, payload, sha1);
        var requests = 0;
        using var core = new LauncherCore(store, new Handler(request =>
        {
            requests++;
            return requests switch
            {
                1 when request.RequestUri!.Host == "bmclapi2.bangbang93.com" =>
                    new(HttpStatusCode.OK) { Content = new ByteArrayContent(payload[..3])
                        { Headers = { ContentLength = payload.Length } } },
                2 when request.RequestUri!.Host == "libraries.minecraft.net"
                    && request.Headers.Range?.Ranges.Single().From == 3 =>
                    new(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(payload[3..])
                        { Headers = { ContentRange = new ContentRangeHeaderValue(3, payload.Length - 1, payload.Length) } } },
                _ => throw new InvalidOperationException("Unexpected retry URL or Range"),
            };
        }));
        var target = Path.Combine(root, "download.jar");
        var logs = new List<string>();
        core.Log += logs.Add;
        await core.Download("https://libraries.minecraft.net/a.jar?secret=private", target, sha1, size: payload.Length);
        if (requests != 2 || !(await File.ReadAllBytesAsync(target)).SequenceEqual(payload)
            || !logs.Single().Contains("source=mirror; retry=0/3; exception=EndOfStreamException")
            || logs.Single().Contains("private"))
            throw new InvalidOperationException("Shared download did not verify resumed content or redact logs");

        var attempts = 0;
        using var blocked = new LauncherCore(store, new Handler(_ =>
        {
            attempts++;
            return new(HttpStatusCode.ServiceUnavailable);
        }));
        var elapsed = Stopwatch.StartNew();
        try
        {
            await blocked.Download("https://unavailable.invalid/a.jar", Path.Combine(root, "unavailable.jar"));
            throw new InvalidOperationException("An unavailable download succeeded");
        }
        catch (HttpRequestException) when (attempts == 4 && elapsed.Elapsed >= TimeSpan.FromSeconds(7)) { }
        store.Config.Settings.DownloadThreads = 2;
        var firstRequests = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var active = 0;
        using var adaptive = new LauncherCore(store, new AsyncHandler(async (_, ct) =>
        {
            var call = Interlocked.Increment(ref calls);
            if (call <= 2)
            {
                if (call == 2)
                    firstRequests.SetResult();
                await firstRequests.Task.WaitAsync(ct);
                return new(HttpStatusCode.ServiceUnavailable);
            }
            if (Interlocked.Increment(ref active) != 1)
                throw new InvalidOperationException("Retries exceeded the reduced concurrency");
            try
            {
                await Task.Delay(100, ct);
                return new(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
            }
            finally { Interlocked.Decrement(ref active); }
        }));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var firstTarget = Path.Combine(root, "batch-1");
        static uint Stripe(string target) => (uint)StringComparer.OrdinalIgnoreCase.GetHashCode(Path.GetFullPath(target)) % 128;
        var secondTarget = Enumerable.Range(2, 128).Select(id => Path.Combine(root, "batch-" + id))
            .First(target => Stripe(target) != Stripe(firstTarget));
        await adaptive.DownloadMany(new[] { firstTarget, secondTarget }, (target, ct) =>
            adaptive.Download("https://fixture.invalid/" + Path.GetFileName(target), target,
                sha1, size: payload.Length, ct: ct), deadline.Token);

        const string token = "FixtureSecretNotForExport";
        using var process = new Process();
        var game = Path.Combine(root, "game with spaces");
        Directory.CreateDirectory(Path.Combine(game, "logs"));
        var launchLog = Path.Combine(root, "launcher.log");
        await File.WriteAllTextAsync(launchLog, "launcher " + token);
        await File.WriteAllTextAsync(Path.Combine(game, "logs", "latest.log"), "game " + token);
        var zip = Path.Combine(root, "error.zip");
        GameCrashArchive.Remember(process, "java.exe", game, ["--accessToken", token], token);
        await GameCrashArchive.Export(zip, process, game, launchLog, "exit code 1");
        using var report = ZipFile.OpenRead(zip);
        string Read(string name)
        {
            using var reader = new StreamReader(report.GetEntry(name)!.Open());
            return reader.ReadToEnd();
        }
        var batch = Read("launch.bat");
        var encoded = string.Concat(batch.Split("\r\n").Where(line => line.StartsWith("rem CMD ")).Select(line => line[8..]));
        var command = Encoding.UTF8.GetString(Convert.FromBase64String(encoded));
        if (!command.Contains(game) || !command.Contains("--accessToken") || command.Contains(token)
            || !Read("latest.log").Contains("game [REDACTED]")
            || !Read("launcher.log").Contains("launcher [REDACTED]")
            || Read("report.txt") != "exit code 1")
            throw new InvalidOperationException("Crash ZIP is missing diagnostic files or leaked an access token");
        Console.WriteLine("PASS bounded backoff, mirror fallback, verified Range resume, and redacted crash ZIP");
    }

    // 验证旧地址回退保留哈希校验，并且不会转发签名参数或绕过权限错误。
    // Verify that CDN fallback preserves hash validation and never forwards signed queries or bypasses permission errors.
    static async Task PackCdnFallback(Store store, string root, byte[] payload, string sha1)
    {
        const string path = "/files/5659/871/example%2Bforge.jar";
        foreach (var mode in new[] { "valid", "corrupt", "forbidden", "signed" })
        {
            var requests = new List<Uri>();
            using var core = new LauncherCore(store, new Handler(request =>
            {
                var uri = request.RequestUri!;
                requests.Add(uri);
                if (uri.Host == "edge.forgecdn.net")
                    return new(mode == "forbidden" ? HttpStatusCode.Forbidden : HttpStatusCode.NotFound);
                if (uri.AbsoluteUri != "https://mediafilez.forgecdn.net" + path || mode is "forbidden" or "signed")
                    throw new Exception("Unexpected pack CDN fallback");
                return new(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(mode == "corrupt" ? new byte[payload.Length] : payload)
                };
            }));
            var file = new System.Text.Json.Nodes.JsonObject
            {
                ["url"] = "https://edge.forgecdn.net" + path + (mode == "signed" ? "?token=test" : ""),
                ["size"] = (long)payload.Length,
                ["hashes"] = new System.Text.Json.Nodes.JsonObject { ["sha1"] = sha1 },
            };
            var target = Path.Combine(root, mode + ".jar");
            try
            {
                await new ModrinthService(core, store).DownloadFile(file, target, default);
                if (mode != "valid" || !(await File.ReadAllBytesAsync(target)).SequenceEqual(payload))
                    throw new Exception("Unexpected pack CDN result");
            }
            catch (InvalidDataException) when (mode == "corrupt") { }
            catch (HttpRequestException) when (mode is "forbidden" or "signed") { }
            if (requests.Count != (mode is "valid" or "corrupt" ? 2 : 1) || File.Exists(target) != (mode == "valid"))
                throw new Exception("Pack CDN fallback violated request or integrity constraints");
        }
        Console.WriteLine("PASS stale pack CDN fallback, signed URLs, permissions and integrity");
    }

    // 用模拟时间验证突发限制、并发增长、冷却和逐步恢复。
    // Use simulated time to check burst limits, concurrency growth, cooldown and gradual recovery.
    static void AdaptiveLimits()
    {
        if (new Settings().DownloadThreads != 8
            || LauncherCore.DownloadConcurrency(new Settings { DownloadThreads = 0 }) != 1
            || LauncherCore.DownloadConcurrency(new Settings { DownloadThreads = 999 }) != 256)
            throw new Exception("Invalid download thread bounds");

        var policy = new LauncherCore.HostPolicy();
        var now = DateTimeOffset.UtcNow;
        var burst = new LauncherCore.HostPolicy();
        if (burst.Reserve(3, now) != 3 || burst.Reserve(3, now) != 1
            || burst.Reserve(1, now.AddMilliseconds(124)) != 0
            || burst.Reserve(3, now.AddMilliseconds(125)) != 3)
            throw new Exception("Range requests exceeded the rolling host rate limit");
        policy.Reserve(1, now);
        for (int limit = 4; limit <= 16; limit++)
        {
            for (int i = 0; i < 2 * limit; i++)
                policy.Complete(true, now);
            if (policy.Limit != limit)
                throw new Exception("Burst of fast responses raised concurrency too quickly");
            now = now.AddSeconds(2);
            policy.Complete(true, now);
            if (policy.Limit != Math.Min(limit + 1, 16))
                throw new Exception("Unexpected host concurrency ramp");
        }
        policy.Throttle(TimeSpan.FromSeconds(30), now);
        policy.Throttle(TimeSpan.FromSeconds(5), now);
        if (policy.Limit != 1 || policy.NextRequest != now.AddSeconds(30))
            throw new Exception("Shorter cooldown overrode Retry-After");
        now = policy.NextRequest;
        for (int i = 0; i < 10; i++)
        {
            if (policy.Reserve(3, now) != 1 || policy.NextRequest != now.AddSeconds(1))
                throw new Exception("Recovery allowed a burst");
            policy.Complete(true, now);
            now = now.AddSeconds(1);
        }
        policy.Reserve(1, now);
        policy.Complete(true, now);
        policy.Complete(true, now.AddSeconds(2));
        if (policy.Limit != 2)
            throw new Exception("Expected gradual recovery after cooldown");
        Console.WriteLine("PASS adaptive host growth, cooldown and gradual recovery");
    }

    // 用两个核心实例验证主机配额共享、跨主机总上限和等待时的取消。
    // Use two core instances to check shared host limits, global concurrency and cancellation while waiting.
    static async Task HostBudget(string root)
    {
        var store = new Store(root);
        store.Config.Settings.DownloadThreads = 256;
        var host = Guid.NewGuid().ToString("N") + ".invalid";
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        int active = 0, peak = 0, throttled = 0, expected = 4;
        var limited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<HttpResponseMessage> Serve(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.Host == host)
            {
                Interlocked.Increment(ref throttled);
                limited.TrySetResult();
                return new(HttpStatusCode.TooManyRequests)
                {
                    Headers = { RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(60)) }
                };
            }
            var count = Interlocked.Increment(ref active);
            if (count > expected)
                throw new Exception("Exceeded shared host budget");
            if (count == expected)
                Interlocked.Exchange(ref peak, expected);
            await Task.Delay(50, token);
            Interlocked.Decrement(ref active);
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent([1]) };
        }
        using var first = new LauncherCore(store, new AsyncHandler(Serve));
        using var second = new LauncherCore(store, new AsyncHandler(Serve));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        var pending = first.Download($"https://{host}/a", Path.Combine(root, "a"), ct: stop.Token);
        await limited.Task.WaitAsync(deadline.Token);
        var queued = second.Download($"https://{host}/b", Path.Combine(root, "b"), ct: stop.Token);
        try
        {
            // 避开两个等待任务持有的文件锁，防止锁冲突干扰并发测试。
            // Avoid collisions with the per-file locks held by the two waiting downloads.
            int Stripe(string name) => StringComparer.OrdinalIgnoreCase.GetHashCode(
                Path.GetFullPath(Path.Combine(root, name))) & 127;
            var paths = Enumerable.Range(0, 200).Select(i => i.ToString())
                .Where(name => Stripe(name) != Stripe("a") && Stripe(name) != Stripe("b"))
                .DistinctBy(Stripe).Take(40).ToArray();
            await Task.WhenAll(paths.Take(20).Select((name, i) =>
                (i % 2 == 0 ? first : second).Download($"https://other.invalid/{name}",
                    Path.Combine(root, name), ct: deadline.Token)));
            if (peak != 4)
                throw new Exception("Expected four initial slots on a new host");
            peak = 0;
            expected = store.Config.Settings.DownloadThreads = 2;
            await Task.WhenAll(paths.Skip(20).Select((name, i) =>
                (i % 2 == 0 ? first : second).Download($"https://server{i % 3}.invalid/{name}",
                    Path.Combine(root, name), ct: deadline.Token)));
            await Task.Delay(5100, deadline.Token);
        }
        finally { stop.Cancel(); }
        try { await Task.WhenAll(pending, queued); }
        catch (OperationCanceledException) when (pending.IsCanceled && queued.IsCanceled) { }
        if (peak != 2 || throttled != 1 || !pending.IsCanceled || !queued.IsCanceled)
            throw new Exception("Host budget or shared throttling failed");
        Console.WriteLine("PASS shared per-host budget, independent hosts and cancellable throttling");
    }

    // 模拟分片重叠下载、服务器拒绝分片、内容损坏及取消后的清理。
    // Simulate concurrent ranges, rejected range requests, corrupt content and cleanup after cancellation.
    static async Task SegmentedDownloads(string root)
    {
        var store = new Store(root);
        var data = new byte[24 * 1024 * 1024 + 5];
        new Random(75).NextBytes(data);
        var hash = Convert.ToHexString(SHA1.HashData(data));
        foreach (var mode in new[] { "parallel", "two", "ignored", "invalid", "rejected", "corrupt", "cancel", "single", "batch" })
        {
            store.Config.Settings.DownloadThreads = mode switch { "single" => 1, "two" => 2, _ => 256 };
            var target = Path.Combine(root, mode + ".jar");
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var overlap = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int requests = 0, ranges = 0;
            long bytes = 0;
            using var core = new LauncherCore(store, new AsyncHandler(async (request, token) =>
            {
                Interlocked.Increment(ref requests);
                var range = request.Headers.Range?.Ranges.Single();
                if (range == null)
                    return new(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
                if (Interlocked.Increment(ref ranges) == 3)
                    overlap.TrySetResult();
                if (mode == "ignored")
                    return new(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
                if (mode == "rejected")
                    return new(HttpStatusCode.RequestedRangeNotSatisfiable);
                var start = (int)range.From!.Value;
                var end = (int)range.To!.Value;
                if (start > 0 && mode == "parallel")
                    await overlap.Task.WaitAsync(token);
                if (start > 0 && mode == "cancel")
                {
                    cancel.Cancel();
                    token.ThrowIfCancellationRequested();
                }
                var content = new ByteArrayContent(data, mode == "corrupt" ? 0 : start, end - start + 1);
                content.Headers.ContentRange = new ContentRangeHeaderValue(
                    mode == "invalid" && start > 0 ? 0 : start, end, data.Length);
                return new(HttpStatusCode.PartialContent) { Content = content };
            }));
            core.DownloadBytes += count => Interlocked.Add(ref bytes, count);
            Task Fetch(CancellationToken token) =>
                core.Download($"https://{mode}.invalid/client.jar", target, hash, size: data.Length, ct: token);
            try
            {
                if (mode == "batch")
                    await core.DownloadMany(new[] { 1 }, (_, token) => Fetch(token), cancel.Token);
                else
                    await Fetch(cancel.Token);
                if (mode == "cancel" || !(await File.ReadAllBytesAsync(target)).SequenceEqual(data)
                    || (mode == "parallel" && (ranges != 3 || requests != 3 || bytes != data.Length))
                    || (mode == "two" && (ranges != 2 || requests != 2 || bytes != data.Length))
                    || (mode == "ignored" && (ranges != 1 || requests != 1))
                    || (mode == "invalid" && (ranges < 2 || requests != ranges + 1))
                    || (mode == "rejected" && (ranges != 1 || requests != 2))
                    || (mode == "corrupt" && (ranges != 3 || requests != 4))
                    || (mode is "single" or "batch" && (ranges != 0 || requests != 1)))
                    throw new Exception($"Unexpected segmented download result: {mode}");
            }
            catch (OperationCanceledException) when (mode == "cancel" && ranges >= 2 && !File.Exists(target)) { }
            if (Directory.EnumerateFiles(root, "*.part").Any())
                throw new Exception($"Leaked temporary file: {mode}");
        }
        Console.WriteLine("PASS parallel ranges, integrity, fallback, cancellation and concurrency limits");
    }

    sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(send(request));
        }
    }

    sealed class AsyncHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            send(request, ct);
    }
}
