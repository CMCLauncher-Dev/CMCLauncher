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
        var store = new Store(root);
        store.Config.Settings.GameDownloadSource = "mirror";
        var payload = Encoding.UTF8.GetBytes("complete");
        var sha1 = Convert.ToHexString(SHA1.HashData(payload));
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
            await blocked.Download("https://fixture.invalid/a.jar", Path.Combine(root, "unavailable.jar"));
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

        store.Config.Settings.DownloadThreads = 4;
        store.Config.Settings.GameDownloadSource = "mirror";
        var largePayload = new byte[2 * 1024 * 1024 + 262_144];
        new Random(75).NextBytes(largePayload);
        var largeSha1 = Convert.ToHexString(SHA1.HashData(largePayload));
        var rangeRequests = 0;
        var chunkInFlight = 0;
        var maxChunkConcurrency = 0;
        var chunkDropped = 0;
        using var chunked = new LauncherCore(store, new AsyncHandler(async (request, ct) =>
        {
            var range = request.Headers.Range?.Ranges.Single();
            if (range is not { From: long from, To: long to })
                throw new InvalidOperationException("Expected Range request for large file");
            Interlocked.Increment(ref rangeRequests);
            var now = Interlocked.Increment(ref chunkInFlight);
            while (true)
            {
                var prev = Volatile.Read(ref maxChunkConcurrency);
                if (now <= prev || Interlocked.CompareExchange(ref maxChunkConcurrency, now, prev) == prev)
                    break;
            }
            try
            {
                await Task.Delay(40, ct);
                if (from > 0 && request.RequestUri!.Host == "bmclapi2.bangbang93.com"
                    && Interlocked.CompareExchange(ref chunkDropped, 1, 0) == 0)
                {
                    var partialLen = Math.Min(1024, (int)(to - from + 1) / 2);
                    var truncated = new ByteArrayContent(largePayload, (int)from, partialLen);
                    truncated.Headers.ContentRange = new ContentRangeHeaderValue(from, to, largePayload.Length);
                    truncated.Headers.ContentLength = to - from + 1;
                    return new(HttpStatusCode.PartialContent) { Content = truncated };
                }
                var slice = new ByteArrayContent(largePayload, (int)from, (int)(to - from + 1));
                slice.Headers.ContentRange = new ContentRangeHeaderValue(from, to, largePayload.Length);
                return new(HttpStatusCode.PartialContent) { Content = slice };
            }
            finally { Interlocked.Decrement(ref chunkInFlight); }
        }));
        var largeTarget = Path.Combine(root, "large.jar");
        await chunked.Download("https://libraries.minecraft.net/large.jar", largeTarget, largeSha1, size: largePayload.Length);
        if (rangeRequests < 4 || maxChunkConcurrency < 2 || chunkDropped != 1
            || !(await File.ReadAllBytesAsync(largeTarget)).SequenceEqual(largePayload))
            throw new InvalidOperationException("Multi-threaded chunked download did not parallelize or recover cleanly");

        var fullRequests = 0;
        using var noRange = new LauncherCore(store, new Handler(_ =>
        {
            fullRequests++;
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(largePayload) };
        }));
        var noRangeTarget = Path.Combine(root, "no-range.jar");
        await noRange.Download("https://libraries.minecraft.net/no-range.jar", noRangeTarget, largeSha1, size: largePayload.Length);
        if (fullRequests != 1 || !(await File.ReadAllBytesAsync(noRangeTarget)).SequenceEqual(largePayload))
            throw new InvalidOperationException("Server ignoring Range did not reuse the 200 OK response");

        var detectedIgnoreGets = 0;
        using var detectedIgnoreRange = new LauncherCore(store, new Handler(_ =>
        {
            Interlocked.Increment(ref detectedIgnoreGets);
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(largePayload),
            };
            response.Headers.AcceptRanges.Add("bytes");
            response.Headers.ETag = new EntityTagHeaderValue("\"v1\"");
            return response;
        }));
        var detectedIgnoreTarget = Path.Combine(root, "detected-ignore-range.jar");
        await detectedIgnoreRange.Download("https://fixture.invalid/detected-ignore-range.jar", detectedIgnoreTarget);
        if (detectedIgnoreGets < 2 || !(await File.ReadAllBytesAsync(detectedIgnoreTarget)).SequenceEqual(largePayload))
            throw new InvalidOperationException("Detected-size chunked download did not fall back to single-stream when Range was ignored");

        var sparseOuterGets = 0;
        using var sparseRecovery = new LauncherCore(store, new Handler(request =>
        {
            if (request.Headers.Range?.Ranges.SingleOrDefault() is { From: long from, To: long to })
            {
                if (from == largePayload.Length / 4)
                    return new(HttpStatusCode.ServiceUnavailable);
                var slice = new ByteArrayContent(largePayload, (int)from, (int)(to - from + 1));
                slice.Headers.ContentRange = new ContentRangeHeaderValue(from, to, largePayload.Length);
                var partial = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = slice };
                partial.Headers.ETag = new EntityTagHeaderValue("\"v2\"");
                return partial;
            }
            if (request.Headers.Range != null)
                throw new InvalidOperationException("Sparse chunked temp file was not cleared before prefix resumption");
            Interlocked.Increment(ref sparseOuterGets);
            var full = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(largePayload),
            };
            full.Headers.AcceptRanges.Add("bytes");
            full.Headers.ETag = new EntityTagHeaderValue("\"v2\"");
            return full;
        }));
        var sparseTarget = Path.Combine(root, "sparse-recovery.jar");
        await sparseRecovery.Download("https://fixture.invalid/sparse-recovery.jar", sparseTarget);
        if (sparseOuterGets != 2 || !(await File.ReadAllBytesAsync(sparseTarget)).SequenceEqual(largePayload))
            throw new InvalidOperationException("Failed chunked download without hash did not discard sparse temp file");

        store.Config.Settings.DownloadThreads = 1;
        store.Config.Settings.GameDownloadSource = "auto";
        var officialHits = 0;
        var mirrorHits = 0;
        using var batchSwitch = new LauncherCore(store, new Handler(request =>
        {
            if (request.RequestUri!.Host == "libraries.minecraft.net")
            {
                Interlocked.Increment(ref officialHits);
                return new(HttpStatusCode.ServiceUnavailable);
            }
            Interlocked.Increment(ref mirrorHits);
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
        }));
        var switchTargets = Enumerable.Range(1, 3).Select(i => Path.Combine(root, $"switch-{i}.jar")).ToArray();
        await batchSwitch.DownloadMany(switchTargets, (target, ct) =>
            batchSwitch.Download("https://libraries.minecraft.net/" + Path.GetFileName(target), target,
                sha1, size: payload.Length, ct: ct));
        if (officialHits != 1 || mirrorHits != 3)
            throw new InvalidOperationException("Batch download did not switch source preference after primary failure");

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