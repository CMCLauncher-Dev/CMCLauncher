// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 弹性下载（partial  LauncherCore）：实现批量下载、中断恢复与下载范围校验等健壮下载逻辑。
//
// Resilient  downloads  (partial  LauncherCore):  implements  robust  download 
// logic  such  as  batch  downloads,  interruption  recovery,  and  download 
// range  validation.
// ============================================================================

using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace CMCLauncher;

public sealed partial class LauncherCore
{
    // 本地文件校验与网络请求各有独立的并发上限。
    // Local file verification and network requests have separate concurrency limits.
    static readonly SemaphoreSlim DigestSlots = new(16, 16);

    internal static async Task<bool> MatchesDigest(
        string path,
        string expected,
        string algorithm,
        CancellationToken ct
    )
    {
        await new BackgroundWork(ct);
        await DigestSlots.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var hash = IncrementalHash.CreateHash(
                algorithm switch
                {
                    "sha512" => HashAlgorithmName.SHA512,
                    "sha256" => HashAlgorithmName.SHA256,
                    _ => HashAlgorithmName.SHA1,
                }
            );
            await using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                1,
                FileOptions.Asynchronous | FileOptions.SequentialScan
            );
            using var owner = MemoryPool<byte>.Shared.Rent(128 * 1024);
            var buffer = owner.Memory;
            int count;
            while ((count = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) != 0)
                hash.AppendData(buffer.Span[..count]);
            return Convert
                .ToHexString(hash.GetHashAndReset())
                .Equals(expected, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            DigestSlots.Release();
        }
    }

    // 请求选项标记：表明该请求是显式下载（用于代理/证书策略区分）。
    // Request option flag: marks the request as an explicit download (used by proxy/certificate policies).
    static readonly HttpRequestOptionsKey<bool> ExplicitDownloadSource = new("ExplicitDownloadSource");

    // 当前下载批次的并发控制器；AsyncLocal 保证每个调用链持有独立的批次实例。
    // The current download batch concurrency controller; AsyncLocal ensures each call chain holds its own batch.
    readonly AsyncLocal<DownloadBatch?> downloadBatch = new();

    // 同一进程中的所有核心实例和下载批次共享主机配额。
    // All core instances and batches in this process share the per-host budget.
    static readonly ConcurrentDictionary<string, DownloadHost> DownloadHosts = new(StringComparer.OrdinalIgnoreCase);

    internal sealed class HostPolicy
    {
        public const int Maximum = 16;
        public int Limit { get; private set; } = 4;
        public DateTimeOffset NextRequest { get; private set; }
        DateTimeOffset recoverUntil, lastGrowth, lastSuccess;
        int successes;
        // 小文件可能瞬间完成，因此滑动窗口按请求计数，每个分片各占一次。
        // Small files can finish almost instantly. Count each range in the rolling window.
        const int Burst = 4;
        static readonly TimeSpan Window = TimeSpan.FromMilliseconds(125);
        readonly Queue<DateTimeOffset> starts = new(Burst);

        public DateTimeOffset ReadyAt(DateTimeOffset now)
        {
            while (starts.TryPeek(out var start) && now - start >= Window)
                starts.Dequeue();
            if (starts.Count == Burst && starts.Peek() + Window > NextRequest)
                return starts.Peek() + Window;
            return NextRequest;
        }

        public int Reserve(int requested, DateTimeOffset now)
        {
            if (ReadyAt(now) > now)
                return 0;
            if (now < recoverUntil)
            {
                NextRequest = now.AddSeconds(1);
                requested = 1;
            }
            if (now - lastSuccess > TimeSpan.FromMinutes(1))
            {
                Limit = Math.Min(Limit, 4);
                successes = 0;
                lastGrowth = now;
            }
            var count = Math.Min(Burst - starts.Count, Math.Min(requested, Limit));
            for (int i = 0; i < count; i++)
                starts.Enqueue(now);
            return count;
        }

        // 只有连续成功次数和等待时间都达标时，才增加一个并发名额。
        // Raise the limit by one only after both the success threshold and the growth interval are met.
        public void Complete(bool success, DateTimeOffset now)
        {
            if (!success || now < recoverUntil)
            {
                successes = 0;
                lastGrowth = now;
                return;
            }
            lastSuccess = now;
            if (Limit < Maximum && ++successes >= 2 * Limit && now - lastGrowth >= TimeSpan.FromSeconds(2))
            {
                Limit++;
                successes = 0;
                lastGrowth = now;
            }
        }

        // 限流时降至单路，后续响应只能延长冷却期。恢复后的前十秒每秒放行一次。
        // Drop to one slot and never shorten a cooldown. Admit one request per second for the first ten seconds of recovery.
        public void Throttle(TimeSpan delay, DateTimeOffset now)
        {
            Limit = 1;
            successes = 0;
            var until = delay >= DateTimeOffset.MaxValue - now ? DateTimeOffset.MaxValue : now + delay;
            if (until > NextRequest)
                NextRequest = until;
            recoverUntil = NextRequest > DateTimeOffset.MaxValue.AddSeconds(-10)
                ? DateTimeOffset.MaxValue : NextRequest.AddSeconds(10);
            lastGrowth = recoverUntil;
        }
    }

    sealed class DownloadHost
    {
        // 同时预留全局和主机名额，等待主机冷却时不占用全局名额。
        // Reserve both budgets atomically. A cooling host never occupies global slots.
        static readonly object Gate = new();
        static TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        static int globalActive;
        readonly HostPolicy policy = new();
        Task wake = Task.CompletedTask;
        int active;

        public async Task<int> Enter(int requested, Settings settings, CancellationToken ct)
        {
            while (true)
            {
                Task wait;
                lock (Gate)
                {
                    ct.ThrowIfCancellationRequested();
                    var now = DateTimeOffset.UtcNow;
                    var delay = policy.ReadyAt(now) - now;
                    var free = DownloadConcurrency(settings) - globalActive;
                    if (free <= 0 || active >= policy.Limit)
                        wait = changed.Task;
                    else if (delay > TimeSpan.Zero)
                    {
                        // 同一主机的等待者共用一个计时器，各自仍可独立取消。
                        // Share one timer across all waiters. Each caller can still cancel independently.
                        if (wake.IsCompleted)
                            wake = Task.Delay(delay > TimeSpan.FromMinutes(1) ? TimeSpan.FromMinutes(1)
                                : TimeSpan.FromMilliseconds(Math.Ceiling(delay.TotalMilliseconds)));
                        wait = wake;
                    }
                    else
                    {
                        var reserved = policy.Reserve(active == 0 ? Math.Min(free, requested) : 1, now);
                        active += reserved;
                        globalActive += reserved;
                        return reserved;
                    }
                }
                await wait.WaitAsync(ct);
            }
        }

        public void Leave(int reserved, bool success)
        {
            lock (Gate)
            {
                active -= reserved;
                globalActive -= reserved;
                policy.Complete(success, DateTimeOffset.UtcNow);
                changed.TrySetResult();
                changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }

        public void CheckSegment()
        {
            lock (Gate)
                if (DateTimeOffset.UtcNow < policy.NextRequest)
                    throw new InvalidDownloadRangeException();
        }

        public void Observe(HttpResponseMessage response, int attempt)
        {
            if (response.StatusCode is not (HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable))
                return;
            var retry = response.Headers.RetryAfter;
            var now = DateTimeOffset.UtcNow;
            var minimum = TimeSpan.FromSeconds((response.StatusCode == HttpStatusCode.TooManyRequests ? 5 : 1) << attempt);
            var delay = retry?.Delta ?? (retry?.Date - now) ?? minimum;
            if (delay < minimum)
                delay = minimum;
            lock (Gate)
                policy.Throttle(delay, now);
        }
    }

    // 下载并发批次：限制同时进行的下载数量，并在连续失败时自动降低并发。
    // Download concurrency batch: limits simultaneous downloads and automatically reduces
    // concurrency after consecutive failures.
    internal sealed class DownloadBatch
    {
        readonly int maximum;

        public DownloadBatch(int maximum)
        {
            limit = this.maximum = maximum;
            largeLimit = Math.Min(8, maximum);
        }

        readonly object gate = new();
        // 不变量（在 gate 锁内维护）：changed != null 当且仅当至少有一个调用方正在 Enter 中等待槽位。
        // Invariant (guarded by gate): changed != null iff at least one caller is waiting in Enter for a slot.
        TaskCompletionSource? changed;
        int limit;
        int successes;
        int activeLarge;
        int largeLimit;
        long sampleStart;
        long sampleBytes;
        double previousRate;
        int active;
        int failures;

        // 进入批次：若已达并发上限则等待有下载完成（Leave 唤醒）。
        // Enters the batch: waits for a download to finish (woken by Leave) when the limit is reached.
        public async Task Enter(bool large, CancellationToken ct)
        {
            while (true)
            {
                Task wait;
                lock (gate)
                {
                    ct.ThrowIfCancellationRequested();
                    if (active < limit && (!large || activeLarge < largeLimit))
                    {
                        active++;
                        if (large && ++activeLarge == 1)
                        {
                            sampleStart = Environment.TickCount64;
                            sampleBytes = 0;
                            previousRate = 0;
                        }
                        return;
                    }
                    changed ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
                    wait = changed.Task;
                }
                await wait.WaitAsync(ct);
            }
        }

        // 仅在大文件下载队列饱和且未处于失败降速恢复期（limit == maximum）时评估吞吐量；
        // 探测增加 largeLimit 时仅在 changed != null（存在等待者）时唤醒并重置。
        // Throughput probing applies only when the large-download queue is saturated and not recovering from failures (limit == maximum);
        // waking waiters when raising largeLimit relies on the invariant that changed != null iff waiters exist.
        internal int RecordLargeBytes(long bytes, long now)
        {
            lock (gate)
            {
                sampleBytes += bytes;
                var elapsed = now - sampleStart;
                if (elapsed < 3000)
                    return largeLimit;
                var rate = (double)sampleBytes / elapsed;
                sampleStart = now;
                sampleBytes = 0;
                if (activeLarge < largeLimit || limit < maximum || changed == null)
                {
                    previousRate = 0;
                    return largeLimit;
                }
                if (previousRate > 0 && rate < previousRate * 0.85)
                    largeLimit = Math.Max(Math.Min(4, maximum), largeLimit - 1);
                else if (rate > previousRate * 1.05 && largeLimit < Math.Min(16, limit))
                {
                    largeLimit++;
                    changed.TrySetResult();
                    changed = null;
                }
                previousRate = rate;
                return largeLimit;
            }
        }

        // 离开批次：释放一个并发槽位并唤醒等待者。
        // Leaves the batch: frees one concurrency slot and wakes waiters.
        public void Leave(bool large)
        {
            lock (gate)
            {
                active--;
                if (large)
                    activeLarge--;
                changed?.TrySetResult();
                changed = null;
            }
        }

        // 记录一次下载结果；连续两次失败后将并发上限减半（最低 1），返回新的上限。
        // Records a download result; after two consecutive failures the limit is halved (min 1),
        // returning the new limit.
        public int? Record(bool failed)
        {
            lock (gate)
            {
                if (!failed)
                {
                    failures = 0;
                    // 恢复后的并发数不得超过用户设定的上限。
                    // Concurrency must stay within the user’s limit during recovery.
                    if (limit < maximum && ++successes >= Math.Max(8, limit * 2))
                    {
                        successes = 0;
                        return ++limit;
                    }
                }
                else
                {
                    successes = 0;
                    if (++failures == 2)
                    {
                        failures = 0;
                        if (limit > 1)
                            return limit = Math.Max(1, limit / 2);
                    }
                }
                return null;
            }
        }
    }

    // 下载响应被中断（网络断开、超时等）时抛出。
    // Thrown when the download response is interrupted (network drop, timeout, etc.).
    sealed class InterruptedDownloadException(Exception inner)
        : IOException("The download response was interrupted.", inner);

    // 服务器返回无效或不可满足的下载范围（断点续传失败）时抛出。
    // Thrown when the server returns an invalid or unsatisfiable download range (resume failure).
    sealed class InvalidDownloadRangeException()
        : IOException("The server returned an invalid or unsatisfiable download range.");

    // 判断异常是否可重试：中断、请求超时、429 或 5xx 服务端错误。
    // Determines whether an exception is retryable: interruption, request timeout, 429 or 5xx server errors.
    static bool RetryableDownload(Exception error) =>
        error is InterruptedDownloadException
        || error is HttpRequestException request
            && (request.StatusCode is null or HttpStatusCode.RequestTimeout or (HttpStatusCode)429
                || (int)request.StatusCode.Value >= 500);

    // 核心下载流程（无锁版本）：校验已有文件 → 选择官方/镜像源 → 断点续传下载 →
    // 校验大小与哈希 → 失败时按策略重试并切换源，最终原子替换目标文件。
    // Core download flow (lock-free): validates the existing file, picks official/mirror sources,
    // resumes the download, validates size and hash, retries with source switching on failure,
    // and finally atomically replaces the target file.
    async Task DownloadUnlocked(
        string url,
        string target,
        string? hash,
        string algorithm,
        long? size,
        CancellationToken ct,
        Func<string, CancellationToken, Task<bool>>? validate,
        AssetVerificationCache? assets
    )
    {
        await new BackgroundWork(ct);
        var hasHash = !string.IsNullOrWhiteSpace(hash);

        // 校验文件是否完整：存在、大小匹配、自定义校验通过且哈希一致。
        // Validates file integrity: exists, size matches, custom validation passes and hash matches.
        async Task<bool> Valid(FileInfo info, bool existing)
        {
            var file = info.FullName;
            if (!info.Exists || (size.HasValue && info.Length != size.Value))
                return false;
            if (validate != null && !await validate(file, ct))
                return false;
            if (!hasHash)
                return true;
            if (
                assets != null
                && existing
                && size.HasValue
                && assets.Matches(info, hash!, size.Value)
            )
                return true;
            if (!await MatchesDigest(file, hash!, algorithm, ct))
                return false;
            if (assets != null && existing)
                assets.Remember(info, hash!);
            return true;
        }

        // 目标文件已完整则直接返回，避免重复下载。
        // Returns immediately when the target file is already complete, avoiding re-download.
        if (await Valid(new FileInfo(target), existing: true))
            return;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var official) || official.Scheme != "https")
            throw new InvalidDataException("下载地址必须使用 HTTPS");
        var mirror = GameMirrorUrl(official);
        var policy = store.Config.Settings.EffectiveGameDownloadSource;
        // 按用户策略排列下载源顺序：镜像优先或官方优先。
        // Orders download sources by user policy: mirror-first or official-first.
        Uri[] sources = mirror == official ? [official]
            : policy == "mirror" ? [mirror, official] : [official, mirror];
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(target))!);
        var temp = target + "." + Guid.NewGuid().ToString("N") + ".part";
        // 断点续传状态：上次部分下载的源、ETag 与总长度。
        // Resume state: the source, ETag and total length of the last partial download.
        Uri? partialSource = null;
        EntityTagHeaderValue? partialTag = null;
        long? partialTotal = null;
        var rejected = new HashSet<Uri>();
        var sourceIndex = 0;
        var batch = downloadBatch.Value;
        var large = size >= 8 * 1024 * 1024;
        try
        {
            // 重试循环：最多 4 次尝试（attempt 0..3），失败后指数退避（1s、2s、4s）。
            // Retry loop: up to 4 attempts (attempt 0..3) with exponential backoff (1s, 2s, 4s).
            for (var attempt = 0; ; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                var endpoint = sources[sourceIndex];
                if (batch != null)
                    await batch.Enter(large, ct);
                var host = DownloadHosts.GetOrAdd(endpoint.IdnHost, static _ => new DownloadHost());
                var parts = 0;
                var completed = false;
                try
                {
                    // 断点续传偏移量；无哈希且源/ETag 变化时从头开始。
                    // Resume offset; restarts from the beginning when there is no hash and the source/ETag changed.
                    var offset =
                        attempt != 0 && new FileInfo(temp) is { Exists: true } part
                            ? part.Length
                            : 0;
                    if (!hasHash && (partialSource != endpoint || partialTag == null))
                        offset = 0;
                    // 批量下载已并发处理多个文件，仅对可校验的独立下载进行分片。
                    // Batches already download files in parallel. Split only standalone downloads with a known size and hash.
                    const int minPartSize = 8 * 1024 * 1024;
                    var requested = batch == null && attempt == 0 && hasHash && size >= 2 * minPartSize
                        ? (int)Math.Min(Math.Min(3, DownloadConcurrency(store.Config.Settings)), size.Value / minPartSize)
                        : 1;
                    parts = await host.Enter(requested, store.Config.Settings, ct);
                    var partSize = size.GetValueOrDefault() / parts;
                    using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
                    request.Options.Set(ExplicitDownloadSource, true);
                    request.Headers.AcceptEncoding.ParseAdd("identity");
                    if (parts > 1)
                        request.Headers.Range = new RangeHeaderValue(0, partSize - 1);
                    else if (offset > 0)
                    {
                        request.Headers.Range = new RangeHeaderValue(offset, null);
                        if (partialSource == endpoint && partialTag != null)
                            request.Headers.IfRange = new RangeConditionHeaderValue(partialTag);
                    }

                    // 响应头超时：镜像源 15s、自动策略 5s、其余 30s，避免慢源长时间阻塞。
                    // Response header timeout: 15s for mirrors, 5s for auto policy, 30s otherwise,
                    // to avoid slow sources blocking for a long time.
                    // 发送请求；将底层 IO 异常与超时统一包装为可重试的中断异常。
                    // Sends the request; wraps low-level IO errors and timeouts into retryable interruption exceptions.
                    async Task<HttpResponseMessage> Send(HttpRequestMessage message, CancellationToken token)
                    {
                        if (parts > 1)
                            host.CheckSegment();
                        using var headerTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                        headerTimeout.CancelAfter(TimeSpan.FromSeconds(
                            endpoint == mirror && mirror != official ? 15 : policy == "auto" ? 5 : 30));
                        try
                        {
                            var result = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, headerTimeout.Token);
                            host.Observe(result, attempt);
                            return result;
                        }
                        catch (IOException ex)
                        {
                            throw new InterruptedDownloadException(ex);
                        }
                        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested
                            && (headerTimeout.IsCancellationRequested || ex.InnerException is TimeoutException))
                        {
                            throw new InterruptedDownloadException(ex);
                        }
                    }
                    using var response = await Send(request, ct);
                    if ((parts > 1 && RangeRejected(response))
                        || (offset > 0 && response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable))
                        throw new InvalidDownloadRangeException();
                    response.EnsureSuccessStatusCode();
                    var headers = response.Content.Headers;
                    var total = headers.ContentLength;
                    // 严格校验 206 部分响应：范围必须与请求偏移、已知总长度及 ETag 一致，
                    // 防止服务器返回错误范围导致文件损坏。
                    // Strictly validates 206 partial responses: the range must match the requested offset,
                    // the known total length and the ETag, preventing corrupted files from wrong ranges.
                    var segmented = parts > 1 && response.StatusCode == HttpStatusCode.PartialContent;
                    if (segmented)
                        total = size;
                    else if (response.StatusCode == HttpStatusCode.PartialContent)
                    {
                        var range = headers.ContentRange;
                        if (offset == 0 || range is not { Unit: "bytes", Length: long length, To: long end }
                            || range.From != offset || end != length - 1 || end < offset
                            || (size ?? partialTotal ?? length) != length
                            || (headers.ContentLength is long count && count != length - offset)
                            || (!hasHash && response.Headers.ETag is { } tag && !tag.Equals(partialTag)))
                            throw new InvalidDownloadRangeException();
                        total = length;
                    }
                    else
                        offset = 0;
                    var responseTotal = size ?? total;
                    if (size.HasValue && total.HasValue && total != size)
                        throw new InvalidDataException("文件大小校验失败");
                    // 记录强 ETag 用于后续 If-Range 校验；弱 ETag 不可用于续传一致性判断。
                    // Records the strong ETag for later If-Range checks; weak ETags cannot verify resume consistency.
                    partialTag = response.Headers.ETag is { IsWeak: false } strongTag ? strongTag
                        : offset > 0 && partialSource == endpoint ? partialTag : null;
                    partialSource = endpoint;
                    partialTotal = responseTotal;
                    // 断点续传、分片下载、元数据、依赖库和可执行文件仍需校验完整的磁盘文件。
                    // Resumed or segmented downloads, metadata, libraries and executables still require full on-disk verification.
                    using var streamed =
                        !segmented
                        && offset == 0
                        && hasHash
                        && algorithm == "sha1"
                        && validate == null
                        && official.Host == "resources.download.minecraft.net"
                            ? IncrementalHash.CreateHash(HashAlgorithmName.SHA1)
                            : null;
                    if (segmented)
                    {
                        try
                        {
                            await DownloadParts(endpoint, response, temp, size!.Value, parts, Send, ct);
                            if (!await Valid(new FileInfo(temp), existing: false))
                                throw new InvalidDownloadRangeException();
                        }
                        catch
                        {
                            // 分片写入失败后文件中可能存在空洞，不能根据文件长度续传。
                            // A failed segmented download may contain gaps. Never resume it from the file length.
                            File.Delete(temp);
                            throw;
                        }
                    }
                    else
                    {
                        await CopyDownload(
                            response.Content,
                            temp,
                            offset,
                            responseTotal,
                            ct,
                            largeBatch: large ? batch : null,
                            streamed: streamed
                        );
                    }
                    var partInfo = new FileInfo(temp);
                    var actual = partInfo.Length;
                    if (responseTotal.HasValue && actual < responseTotal.Value)
                        throw new InterruptedDownloadException(new EndOfStreamException());
                    if (
                        (responseTotal.HasValue && actual != responseTotal.Value)
                        || (
                            !segmented
                            && (
                                streamed != null
                                    ? !Convert
                                        .ToHexString(streamed.GetHashAndReset())
                                        .Equals(hash, StringComparison.OrdinalIgnoreCase)
                                    : !await Valid(partInfo, existing: false)
                            )
                        )
                    )
                        throw new InvalidDataException("文件大小、哈希或内容校验失败");
                    ct.ThrowIfCancellationRequested();
                    // 校验通过后原子替换目标文件。
                    // Atomically replaces the target file after validation passes.
                    File.Move(temp, target, true);
                    completed = true;
                    // 发布后的文件须保留校验时的时间戳。
                    // The published file must retain the timestamp recorded during verification.
                    assets?.Remember(partInfo, hash!, Path.GetFullPath(target));
                    if (batch?.Record(false) is int restored)
                        Log?.Invoke($"Download concurrency restored to {restored}.");
                    DownloadProgress?.Invoke(100);
                    return;
                }
                catch (Exception ex) when (!ct.IsCancellationRequested
                    && (RetryableDownload(ex) || ex is HttpRequestException or InvalidDataException
                        or InvalidDownloadRangeException))
                {
                    // 失败处理：记录日志；不可重试的错误删除临时文件并拉黑该源；
                    // 否则切换到备用源重试，超过 3 次或所有源被拉黑则抛出。
                    // Failure handling: logs the error; non-retryable errors delete the temp file and
                    // blacklist the source; otherwise switches to the alternate source, throwing after
                    // 3 retries or when all sources are blacklisted.
                    var retryable = RetryableDownload(ex);
                    var sourceName = endpoint == official ? "official" : "mirror";
                    var exceptionName = ex is InterruptedDownloadException
                        ? ex.InnerException!.GetType().Name : ex.GetType().Name;
                    var address = endpoint.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped);
                    Log?.Invoke($"Download failed: url={address}; source={sourceName}; retry={attempt}/3; exception={exceptionName}; status={(ex as HttpRequestException)?.StatusCode}");
                    if (retryable && batch?.Record(true) is int reduced)
                        Log?.Invoke($"Download concurrency reduced to {reduced} after consecutive network failures.");
                    if (!retryable)
                    {
                        if (File.Exists(temp))
                            File.Delete(temp);
                        partialTotal = null;
                        if (ex is not InvalidDownloadRangeException)
                            rejected.Add(endpoint);
                    }
                    var alternate = (sourceIndex + 1) % sources.Length;
                    if (attempt == 3 || rejected.Count == sources.Length)
                        throw;
                    if (!rejected.Contains(sources[alternate])
                        && (retryable ? hasHash || partialTag == null || !File.Exists(temp) || attempt > 0 : true))
                        sourceIndex = alternate;
                }
                finally
                {
                    if (parts > 0)
                        host.Leave(parts, completed);
                    batch?.Leave(large);
                }
                await Task.Delay(TimeSpan.FromSeconds(1 << attempt), ct);
            }
        }
        finally
        {
            // 无论成功与否，清理残留的临时文件。
            // Cleans up any leftover temp file regardless of success.
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }

    static bool RangeRejected(HttpResponseMessage response) =>
        response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden
            or HttpStatusCode.RequestedRangeNotSatisfiable;

    // 首个响应已包含第一片。其余分片校验范围后按偏移写入同一临时文件。
    // Reuse the first response for part zero. Validate each remaining range before writing at its offset in the shared temporary file.
    async Task DownloadParts(Uri endpoint, HttpResponseMessage first, string temp, long size, int parts,
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send, CancellationToken ct)
    {
        var stride = size / parts;
        long received = 0;
        void Report(long bytes)
        {
            var done = Interlocked.Add(ref received, bytes);
            DownloadBytes?.Invoke(bytes);
            DownloadProgress?.Invoke(Math.Min(99, 100.0 * done / size));
        }

        void CheckRange(HttpResponseMessage response, long start, long end)
        {
            var headers = response.Content.Headers;
            if (response.StatusCode != HttpStatusCode.PartialContent
                || headers.ContentRange is not { Unit: "bytes" } range
                || range.From != start || range.To != end || range.Length != size
                || (headers.ContentLength is long count && count != end - start + 1))
                throw new InvalidDownloadRangeException();
        }

        CheckRange(first, 0, stride - 1);
        await using var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            1, FileOptions.Asynchronous | FileOptions.RandomAccess);
        await Parallel.ForEachAsync(Enumerable.Range(0, parts),
            new ParallelOptions { MaxDegreeOfParallelism = parts, CancellationToken = ct },
            async (index, token) =>
            {
                var start = index * stride;
                var end = index == parts - 1 ? size - 1 : start + stride - 1;
                if (index == 0)
                {
                    await CopyDownload(first.Content, temp, start, end + 1, token, output, Report);
                    return;
                }
                using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
                request.Options.Set(ExplicitDownloadSource, true);
                request.Headers.AcceptEncoding.ParseAdd("identity");
                request.Headers.Range = new RangeHeaderValue(start, end);
                if (first.Headers.ETag is { IsWeak: false } tag)
                    request.Headers.IfRange = new RangeConditionHeaderValue(tag);
                using var response = await send(request, token);
                if (RangeRejected(response))
                    throw new InvalidDownloadRangeException();
                response.EnsureSuccessStatusCode();
                CheckRange(response, start, end);
                await CopyDownload(response.Content, temp, start, end + 1, token, output, Report);
            });
    }

    // 将响应流拷贝到临时文件：支持追加（断点续传）、30 秒空闲超时检测、
    // 按时间间隔上报进度与字节数。
    // Copies the response stream to the temp file: supports appending (resume), a 30-second
    // idle timeout, and periodic progress/byte reporting.
    async Task CopyDownload(
        HttpContent content,
        string temp,
        long offset,
        long? total,
        CancellationToken ct,
        FileStream? shared = null,
        Action<long>? report = null,
        DownloadBatch? largeBatch = null,
        IncrementalHash? streamed = null
    )
    {
        // 小文件（<= 64 KB）直接由下方池化 64 KB 缓冲区写入，FileStream 缓冲设为 1 避免额外分配。
        // Small files (<= 64 KB) are written from the pooled 64 KB buffer below, so use bufferSize 1 to avoid extra FileStream buffering.
        await using var output = shared != null
            ? null
            : new FileStream(
                temp,
                offset == 0 ? FileMode.Create : FileMode.Append,
                FileAccess.Write,
                FileShare.None,
                total is > 0 and <= 65536 ? 1 : 65536,
                FileOptions.Asynchronous | FileOptions.SequentialScan
            );
        Stream body;
        try { body = await content.ReadAsStreamAsync(ct); }
        catch (IOException ex) { throw new InterruptedDownloadException(ex); }
        await using var input = body;
        var clock = Stopwatch.StartNew();
        using var idleTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (shared == null)
            DownloadProgress?.Invoke(total > 0 ? 100.0 * offset / total.Value : null);
        using var owner = MemoryPool<byte>.Shared.Rent(
            total is > 0 and <= 65536 ? 65536 : DownloadBufferSize
        );
        var buffer = owner.Memory;
        long length = offset, pending = 0;
        while (true)
        {
            int count;
            try
            {
                // 每次读取前设置 30 秒空闲超时，读取后取消，避免慢速连接永久挂起。
                // Sets a 30-second idle timeout before each read and cancels it afterwards,
                // preventing slow connections from hanging forever.
                idleTimeout.CancelAfter(TimeSpan.FromSeconds(30));
                count = await input.ReadAsync(buffer, idleTimeout.Token);
                idleTimeout.CancelAfter(Timeout.InfiniteTimeSpan);
            }
            catch (IOException ex) { throw new InterruptedDownloadException(ex); }
            catch (OperationCanceledException ex) when (!ct.IsCancellationRequested && idleTimeout.IsCancellationRequested)
            {
                throw new InterruptedDownloadException(ex);
            }
            if (count == 0)
                break;
            length += count;
            if (total.HasValue && length > total.Value)
                throw new InvalidDataException("文件大小校验失败");
            if (shared != null)
                await RandomAccess.WriteAsync(shared.SafeFileHandle, buffer[..count], length - count, ct);
            else
                await output!.WriteAsync(buffer[..count], ct);
            streamed?.AppendData(buffer.Span[..count]);
            pending += count;
            // 按固定时间间隔上报进度（上限 99%，完成后由调用方上报 100%）。
            // Reports progress at a fixed interval (capped at 99%; the caller reports 100% on completion).
            if (clock.ElapsedMilliseconds < ProgressIntervalMs)
                continue;
            if (report != null)
                report(pending);
            else
            {
                DownloadProgress?.Invoke(total > 0 ? Math.Min(99, 100.0 * length / total.Value) : null);
                largeBatch?.RecordLargeBytes(pending, Environment.TickCount64);
                DownloadBytes?.Invoke(pending);
            }
            pending = 0;
            clock.Restart();
        }
        if (shared != null && length != total)
            throw new InvalidDownloadRangeException();
        if (pending > 0)
        {
            if (report != null)
                report(pending);
            else
            {
                largeBatch?.RecordLargeBytes(pending, Environment.TickCount64);
                DownloadBytes?.Invoke(pending);
            }
        }
    }
}
