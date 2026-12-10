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
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace CMCLauncher;

public sealed partial class LauncherCore
{
    // 请求选项标记：表明该请求是显式下载（用于代理/证书策略区分）。
    // Request option flag: marks the request as an explicit download (used by proxy/certificate policies).
    static readonly HttpRequestOptionsKey<bool> ExplicitDownloadSource = new("ExplicitDownloadSource");

    // 当前下载批次的并发控制器；AsyncLocal 保证每个调用链持有独立的批次实例。
    // The current download batch concurrency controller; AsyncLocal ensures each call chain holds its own batch.
    readonly AsyncLocal<DownloadBatch?> downloadBatch = new();

    // 下载并发批次：限制同时进行的下载数量，并在连续失败时自动降低并发。
    // Download concurrency batch: limits simultaneous downloads and automatically reduces
    // concurrency after consecutive failures.
    const long MultiThreadThreshold = 2 * 1024 * 1024;
    const long MinChunkSize = 512 * 1024;
    const int MaxChunksPerFile = 16;

    sealed class DownloadBatch(int limit)
    {
        readonly object gate = new();
        readonly int maxLimit = limit;
        TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int active;
        int failures;
        int successes;
        bool preferAlternate;

        public int CurrentLimit
        {
            get
            {
                lock (gate)
                    return limit;
            }
        }

        public bool PreferAlternate
        {
            get
            {
                lock (gate)
                    return preferAlternate;
            }
        }

        public void SetPreferAlternate(bool value)
        {
            lock (gate)
                preferAlternate = value;
        }

        public async Task Enter(CancellationToken ct)
        {
            while (true)
            {
                Task wait;
                lock (gate)
                {
                    ct.ThrowIfCancellationRequested();
                    if (active < limit)
                    {
                        active++;
                        return;
                    }
                    wait = changed.Task;
                }
                await wait.WaitAsync(ct);
            }
        }

        public void Leave()
        {
            lock (gate)
            {
                active--;
                changed.TrySetResult();
                changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }

        public int? Record(bool failed)
        {
            lock (gate)
            {
                if (failed)
                {
                    successes = 0;
                    if (++failures == 2)
                    {
                        failures = 0;
                        if (limit > 1)
                            return limit = Math.Max(1, limit / 2);
                    }
                    return null;
                }
                failures = 0;
                if (limit < maxLimit && ++successes >= 16)
                {
                    successes = 0;
                    limit++;
                    changed.TrySetResult();
                    changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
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
        string url, string target, string? hash, string algorithm, long? size,
        CancellationToken ct, Func<string, CancellationToken, Task<bool>>? validate
    )
    {
        var hasHash = !string.IsNullOrWhiteSpace(hash);

        // 校验文件是否完整：存在、大小匹配、自定义校验通过且哈希一致。
        // Validates file integrity: exists, size matches, custom validation passes and hash matches.
        async Task<bool> Valid(string file)
        {
            if (!File.Exists(file) || (size.HasValue && new FileInfo(file).Length != size.Value))
                return false;
            if (validate != null && !await validate(file, ct))
                return false;
            if (!hasHash)
                return true;
            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read,
                DownloadBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var digest = algorithm switch
            {
                "sha512" => await StreamHash.ComputeAsync(SHA512.Create(), stream, ct),
                "sha256" => await StreamHash.ComputeAsync(SHA256.Create(), stream, ct),
                _ => await StreamHash.ComputeAsync(SHA1.Create(), stream, ct),
            };
            return Convert.ToHexString(digest).Equals(hash, StringComparison.OrdinalIgnoreCase);
        }

        // 目标文件已完整则直接返回，避免重复下载。
        // Returns immediately when the target file is already complete, avoiding re-download.
        if (await Valid(target))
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
        var batch = downloadBatch.Value;
        var sourceIndex = sources.Length > 1 && batch is { PreferAlternate: true } ? 1 : 0;
        var initialSourceIndex = sourceIndex;
        var concurrency = batch?.CurrentLimit ?? DownloadConcurrency(store.Config.Settings);
        var maxWorkers = batch == null
            ? Math.Min(MaxChunksPerFile, concurrency)
            : Math.Min(4, concurrency);
        try
        {
            if (size is long knownSize && knownSize >= MultiThreadThreshold && maxWorkers > 1)
            {
                if (batch != null)
                    await batch.Enter(ct);
                var chunkedDone = false;
                try
                {
                    chunkedDone = await TryDownloadChunked(
                        sources,
                        sourceIndex,
                        official,
                        mirror,
                        policy,
                        temp,
                        knownSize,
                        hasHash,
                        maxWorkers,
                        batch,
                        ct
                    );
                }
                finally { batch?.Leave(); }
                if (chunkedDone && await Valid(temp))
                {
                    ct.ThrowIfCancellationRequested();
                    File.Move(temp, target, true);
                    batch?.Record(false);
                    DownloadProgress?.Invoke(100);
                    return;
                }
                if (File.Exists(temp))
                    File.Delete(temp);
            }
            var allowDetectedChunking = true;
            for (var attempt = 0; ; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                var endpoint = sources[sourceIndex];
                if (batch != null)
                    await batch.Enter(ct);
                var switchedSource = false;
                var immediateRetry = false;
                try
                {
                    var offset = File.Exists(temp) ? new FileInfo(temp).Length : 0;
                    if (!hasHash && (partialSource != endpoint || partialTag == null))
                        offset = 0;
                    using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
                    request.Options.Set(ExplicitDownloadSource, true);
                    request.Headers.AcceptEncoding.ParseAdd("identity");
                    if (offset > 0)
                    {
                        request.Headers.Range = new RangeHeaderValue(offset, null);
                        if (partialSource == endpoint && partialTag != null)
                            request.Headers.IfRange = new RangeConditionHeaderValue(partialTag);
                    }

                    using var response = await SendDownloadRequest(
                        request,
                        DownloadHeaderTimeout(endpoint, official, mirror, policy),
                        ct
                    );
                    if (offset > 0 && response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                        throw new InvalidDownloadRangeException();
                    response.EnsureSuccessStatusCode();
                    var headers = response.Content.Headers;
                    var total = headers.ContentLength;
                    if (response.StatusCode == HttpStatusCode.PartialContent)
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
                    partialTag = response.Headers.ETag is { IsWeak: false } strongTag ? strongTag
                        : offset > 0 && partialSource == endpoint ? partialTag : null;
                    partialSource = endpoint;
                    partialTotal = responseTotal;
                    if (
                        allowDetectedChunking
                        && offset == 0
                        && response.StatusCode == HttpStatusCode.OK
                        && responseTotal is long detectedTotal
                        && detectedTotal >= MultiThreadThreshold
                        && maxWorkers > 1
                        && SupportsByteRanges(response)
                        && (hasHash || partialTag != null)
                    )
                    {
                        try
                        {
                            await DownloadChunksFromInitialResponse(
                                response,
                                endpoint,
                                partialTag,
                                sources,
                                official,
                                mirror,
                                policy,
                                temp,
                                detectedTotal,
                                hasHash,
                                maxWorkers,
                                ct
                            );
                        }
                        catch (Exception ex) when (!ct.IsCancellationRequested)
                        {
                            allowDetectedChunking = false;
                            partialTotal = null;
                            if (ex is InvalidDownloadRangeException)
                                immediateRetry = true;
                            throw;
                        }
                    }
                    else
                        await CopyDownload(response.Content, temp, offset, responseTotal, ct);
                    var actual = new FileInfo(temp).Length;
                    if (responseTotal.HasValue && actual < responseTotal.Value)
                        throw new InterruptedDownloadException(new EndOfStreamException());
                    if ((responseTotal.HasValue && actual != responseTotal.Value) || !await Valid(temp))
                        throw new InvalidDataException("文件大小、哈希或内容校验失败");
                    ct.ThrowIfCancellationRequested();
                    File.Move(temp, target, true);
                    if (sources.Length > 1 && sourceIndex != initialSourceIndex)
                        batch?.SetPreferAlternate(sourceIndex == 1);
                    batch?.Record(false);
                    DownloadProgress?.Invoke(100);
                    return;
                }
                catch (Exception ex) when (!ct.IsCancellationRequested
                    && (RetryableDownload(ex) || ex is HttpRequestException or InvalidDataException
                        or InvalidDownloadRangeException))
                {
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
                    if (sources.Length > 1 && !rejected.Contains(sources[alternate])
                        && (retryable ? hasHash || partialTag == null || !File.Exists(temp) || attempt > 0 : true))
                    {
                        sourceIndex = alternate;
                        switchedSource = true;
                    }
                }
                finally { batch?.Leave(); }
                if (!switchedSource && !immediateRetry)
                    await Task.Delay(TimeSpan.FromSeconds(1 << attempt), ct);
            }
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }

    static TimeSpan DownloadHeaderTimeout(Uri endpoint, Uri official, Uri mirror, string policy) =>
        TimeSpan.FromSeconds(endpoint == mirror && mirror != official ? 15 : policy == "auto" ? 5 : 30);

    static bool SupportsByteRanges(HttpResponseMessage response) =>
        response.Headers.AcceptRanges.Any(unit => unit.Equals("bytes", StringComparison.OrdinalIgnoreCase));

    static (long Start, long End)[] BuildChunkRanges(long total, int workers)
    {
        var count = (int)Math.Clamp(total / MinChunkSize, 1, workers);
        var ranges = new (long Start, long End)[count];
        var baseSize = total / count;
        var remainder = total % count;
        long cursor = 0;
        for (var i = 0; i < count; i++)
        {
            var length = baseSize + (i < remainder ? 1 : 0);
            ranges[i] = (cursor, cursor + length - 1);
            cursor += length;
        }
        return ranges;
    }

    async Task<HttpResponseMessage> SendDownloadRequest(
        HttpRequestMessage request,
        TimeSpan timeout,
        CancellationToken ct
    )
    {
        using var headerTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        headerTimeout.CancelAfter(timeout);
        try
        {
            return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, headerTimeout.Token);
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

    async Task<bool> TryDownloadChunked(
        Uri[] sources,
        int initialSourceIndex,
        Uri official,
        Uri mirror,
        string policy,
        string temp,
        long total,
        bool hasHash,
        int maxWorkers,
        DownloadBatch? batch,
        CancellationToken ct
    )
    {
        var ranges = BuildChunkRanges(total, maxWorkers);
        if (ranges.Length < 2)
            return false;
        for (var offset = 0; offset < sources.Length; offset++)
        {
            var sourceIndex = (initialSourceIndex + offset) % sources.Length;
            var endpoint = sources[sourceIndex];
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
                request.Options.Set(ExplicitDownloadSource, true);
                request.Headers.AcceptEncoding.ParseAdd("identity");
                request.Headers.Range = new RangeHeaderValue(ranges[0].Start, ranges[0].End);
                using var response = await SendDownloadRequest(
                    request,
                    DownloadHeaderTimeout(endpoint, official, mirror, policy),
                    ct
                );
                if (response.StatusCode == HttpStatusCode.OK)
                {
                    if (response.Content.Headers.ContentLength is long cl && cl != total)
                        continue;
                    await CopyDownload(response.Content, temp, 0, total, ct);
                    if (File.Exists(temp) && new FileInfo(temp).Length == total)
                    {
                        if (sources.Length > 1 && sourceIndex != initialSourceIndex)
                            batch?.SetPreferAlternate(sourceIndex == 1);
                        return true;
                    }
                    continue;
                }
                if (response.StatusCode != HttpStatusCode.PartialContent)
                    continue;
                var headers = response.Content.Headers;
                var range = headers.ContentRange;
                var expected = ranges[0].End - ranges[0].Start + 1;
                if (range is not { Unit: "bytes", Length: long length, To: long to }
                    || range.From != 0 || to != ranges[0].End || length != total
                    || (headers.ContentLength is long count && count != expected))
                    continue;
                var strongTag = response.Headers.ETag is { IsWeak: false } tag ? tag : null;
                if (!hasHash && strongTag == null)
                    return false;
                await DownloadChunksFromInitialResponse(
                    response,
                    endpoint,
                    strongTag,
                    sources,
                    official,
                    mirror,
                    policy,
                    temp,
                    total,
                    hasHash,
                    maxWorkers,
                    ct
                );
                if (File.Exists(temp) && new FileInfo(temp).Length == total)
                {
                    if (sources.Length > 1 && sourceIndex != initialSourceIndex)
                        batch?.SetPreferAlternate(sourceIndex == 1);
                    return true;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                if (File.Exists(temp))
                    File.Delete(temp);
            }
        }
        return false;
    }

    async Task DownloadChunksFromInitialResponse(
        HttpResponseMessage initialResponse,
        Uri initialEndpoint,
        EntityTagHeaderValue? initialTag,
        Uri[] sources,
        Uri official,
        Uri mirror,
        string policy,
        string temp,
        long total,
        bool hasHash,
        int maxWorkers,
        CancellationToken ct
    )
    {
        var ranges = BuildChunkRanges(total, maxWorkers);
        var chunkSources = hasHash ? sources : new[] { initialEndpoint };
        var startIndex = Array.IndexOf(chunkSources, initialEndpoint);
        if (startIndex < 0)
            startIndex = 0;
        var progressGate = new object();
        long downloaded = 0, pendingBytes = 0;
        var clock = Stopwatch.StartNew();
        DownloadProgress?.Invoke(0);
        void ReportChunkProgress(long bytes)
        {
            double? percent = null;
            long emitBytes = 0;
            lock (progressGate)
            {
                downloaded += bytes;
                pendingBytes += bytes;
                if (clock.ElapsedMilliseconds >= ProgressIntervalMs)
                {
                    percent = Math.Min(99, 100.0 * downloaded / total);
                    emitBytes = pendingBytes;
                    pendingBytes = 0;
                    clock.Restart();
                }
            }
            if (emitBytes > 0)
            {
                DownloadProgress?.Invoke(percent);
                DownloadBytes?.Invoke(emitBytes);
            }
        }
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Exception? firstError = null;
        void RecordFailure(Exception ex)
        {
            if (ex is not OperationCanceledException || ct.IsCancellationRequested)
                Interlocked.CompareExchange(ref firstError, ex, null);
            linked.Cancel();
        }
        var completed = false;
        try
        {
            using (var handle = File.OpenHandle(
                temp,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                FileOptions.Asynchronous | FileOptions.RandomAccess,
                preallocationSize: total
            ))
            {
                var tasks = new Task[ranges.Length];
                tasks[0] = Task.Run(async () =>
                {
                    try
                    {
                        var (start, end) = ranges[0];
                        var expected = end - start + 1;
                        long chunkWritten = 0;
                        try
                        {
                            await CopyChunkToHandle(
                                initialResponse.Content,
                                handle,
                                start,
                                expected,
                                bytes =>
                                {
                                    chunkWritten += bytes;
                                    ReportChunkProgress(bytes);
                                },
                                linked.Token
                            );
                        }
                        catch (InterruptedDownloadException) when (!linked.Token.IsCancellationRequested)
                        {
                            var resumeIndex = chunkSources.Length > 1 ? (startIndex + 1) % chunkSources.Length : startIndex;
                            await DownloadSingleChunk(
                                handle,
                                start + chunkWritten,
                                end,
                                total,
                                chunkSources,
                                resumeIndex,
                                official,
                                mirror,
                                policy,
                                hasHash,
                                initialTag,
                                ReportChunkProgress,
                                linked.Token
                            );
                        }
                    }
                    catch (Exception ex)
                    {
                        RecordFailure(ex);
                        throw;
                    }
                }, linked.Token);
                for (var i = 1; i < ranges.Length; i++)
                {
                    var (start, end) = ranges[i];
                    tasks[i] = Task.Run(async () =>
                    {
                        try
                        {
                            await DownloadSingleChunk(
                                handle,
                                start,
                                end,
                                total,
                                chunkSources,
                                startIndex,
                                official,
                                mirror,
                                policy,
                                hasHash,
                                initialTag,
                                ReportChunkProgress,
                                linked.Token
                            );
                        }
                        catch (Exception ex)
                        {
                            RecordFailure(ex);
                            throw;
                        }
                    }, linked.Token);
                }
                try
                {
                    await Task.WhenAll(tasks);
                }
                catch
                {
                    if (firstError != null)
                        ExceptionDispatchInfo.Capture(firstError).Throw();
                    throw;
                }
                if (RandomAccess.GetLength(handle) != total)
                    throw new InvalidDataException("文件大小校验失败");
            }
            completed = true;
        }
        finally
        {
            if (!completed && File.Exists(temp))
                File.Delete(temp);
        }
        if (pendingBytes > 0)
            DownloadBytes?.Invoke(pendingBytes);
    }

    async Task DownloadSingleChunk(
        SafeFileHandle handle,
        long start,
        long end,
        long total,
        Uri[] sources,
        int initialSourceIndex,
        Uri official,
        Uri mirror,
        string policy,
        bool hasHash,
        EntityTagHeaderValue? expectedTag,
        Action<long> onBytes,
        CancellationToken ct
    )
    {
        var currentStart = start;
        var sourceIndex = initialSourceIndex;
        var rejected = new HashSet<Uri>();
        for (var attempt = 0; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            var endpoint = sources[sourceIndex];
            var expected = end - currentStart + 1;
            if (expected <= 0)
                return;
            long chunkWritten = 0;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
                request.Options.Set(ExplicitDownloadSource, true);
                request.Headers.AcceptEncoding.ParseAdd("identity");
                request.Headers.Range = new RangeHeaderValue(currentStart, end);
                if (!hasHash && expectedTag != null)
                    request.Headers.IfRange = new RangeConditionHeaderValue(expectedTag);
                using var response = await SendDownloadRequest(
                    request,
                    DownloadHeaderTimeout(endpoint, official, mirror, policy),
                    ct
                );
                if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                    throw new InvalidDownloadRangeException();
                response.EnsureSuccessStatusCode();
                if (response.StatusCode != HttpStatusCode.PartialContent)
                    throw new InvalidDownloadRangeException();
                var headers = response.Content.Headers;
                var range = headers.ContentRange;
                if (range is not { Unit: "bytes", Length: long length, To: long to }
                    || range.From != currentStart || to != end || length != total
                    || (headers.ContentLength is long count && count != expected)
                    || (!hasHash && response.Headers.ETag is { } tag && expectedTag != null && !tag.Equals(expectedTag)))
                    throw new InvalidDownloadRangeException();
                await CopyChunkToHandle(
                    response.Content,
                    handle,
                    currentStart,
                    expected,
                    bytes =>
                    {
                        chunkWritten += bytes;
                        onBytes(bytes);
                    },
                    ct
                );
                return;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested
                && (RetryableDownload(ex) || ex is HttpRequestException or InvalidDownloadRangeException))
            {
                currentStart += chunkWritten;
                var retryable = RetryableDownload(ex);
                if (!retryable)
                    rejected.Add(endpoint);
                var alternate = (sourceIndex + 1) % sources.Length;
                if (attempt == 3 || rejected.Count == sources.Length)
                    throw;
                var switched = false;
                if (sources.Length > 1 && !rejected.Contains(sources[alternate]))
                {
                    sourceIndex = alternate;
                    switched = true;
                }
                if (!switched)
                    await Task.Delay(TimeSpan.FromMilliseconds(250 * (1 << attempt)), ct);
            }
        }
    }

    async Task CopyChunkToHandle(
        HttpContent content,
        SafeFileHandle handle,
        long fileOffset,
        long expectedLength,
        Action<long> onBytes,
        CancellationToken ct
    )
    {
        Stream body;
        try { body = await content.ReadAsStreamAsync(ct); }
        catch (IOException ex) { throw new InterruptedDownloadException(ex); }
        await using var input = body;
        using var idleTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var buffer = ArrayPool<byte>.Shared.Rent(DownloadBufferSize);
        long written = 0;
        try
        {
            while (written < expectedLength)
            {
                var toRead = (int)Math.Min(DownloadBufferSize, expectedLength - written);
                int count;
                try
                {
                    idleTimeout.CancelAfter(TimeSpan.FromSeconds(15));
                    count = await input.ReadAsync(buffer.AsMemory(0, toRead), idleTimeout.Token);
                    idleTimeout.CancelAfter(Timeout.InfiniteTimeSpan);
                }
                catch (IOException ex) { throw new InterruptedDownloadException(ex); }
                catch (OperationCanceledException ex) when (!ct.IsCancellationRequested && idleTimeout.IsCancellationRequested)
                {
                    throw new InterruptedDownloadException(ex);
                }
                if (count == 0)
                    break;
                await RandomAccess.WriteAsync(handle, buffer.AsMemory(0, count), fileOffset + written, ct);
                written += count;
                onBytes(count);
            }
            if (written < expectedLength)
                throw new InterruptedDownloadException(new EndOfStreamException());
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    // 将响应流拷贝到临时文件：支持追加（断点续传）、30 秒空闲超时检测、
    // 按时间间隔上报进度与字节数。
    // Copies the response stream to the temp file: supports appending (resume), a 30-second
    // idle timeout, and periodic progress/byte reporting.
    async Task CopyDownload(HttpContent content, string temp, long offset, long? total, CancellationToken ct)
    {
        await using var output = new FileStream(temp, offset == 0 ? FileMode.Create : FileMode.Append,
            FileAccess.Write, FileShare.None, DownloadBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        Stream body;
        try { body = await content.ReadAsStreamAsync(ct); }
        catch (IOException ex) { throw new InterruptedDownloadException(ex); }
        await using var input = body;
        var clock = Stopwatch.StartNew();
        using var idleTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        DownloadProgress?.Invoke(total > 0 ? 100.0 * offset / total.Value : null);
        var buffer = new byte[DownloadBufferSize];
        long length = offset, pending = 0;
        while (true)
        {
            int count;
            try
            {
                // 每次读取前设置 30 秒空闲超时，读取后取消，避免慢速连接永久挂起。
                // Sets a 30-second idle timeout before each read and cancels it afterwards,
                // preventing slow connections from hanging forever.
                idleTimeout.CancelAfter(TimeSpan.FromSeconds(15));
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
            await output.WriteAsync(buffer.AsMemory(0, count), ct);
            pending += count;
            // 按固定时间间隔上报进度（上限 99%，完成后由调用方上报 100%）。
            // Reports progress at a fixed interval (capped at 99%; the caller reports 100% on completion).
            if (clock.ElapsedMilliseconds < ProgressIntervalMs)
                continue;
            DownloadProgress?.Invoke(total > 0 ? Math.Min(99, 100.0 * length / total.Value) : null);
            DownloadBytes?.Invoke(pending);
            pending = 0;
            clock.Restart();
        }
        if (pending > 0)
            DownloadBytes?.Invoke(pending);
    }
}
