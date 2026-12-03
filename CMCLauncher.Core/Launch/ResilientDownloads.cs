// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 弹性下载（partial  LauncherCore）：实现批量下载、中断恢复与下载范围校验等健壮下载逻辑。
//
// Resilient  downloads  (partial  LauncherCore):  implements  robust  download 
// logic  such  as  batch  downloads,  interruption  recovery,  and  download 
// range  validation.
// ============================================================================

using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace CMCLauncher;

public sealed partial class LauncherCore
{
    static readonly HttpRequestOptionsKey<bool> ExplicitDownloadSource = new("ExplicitDownloadSource");
    readonly AsyncLocal<DownloadBatch?> downloadBatch = new();

    sealed class DownloadBatch(int limit)
    {
        readonly object gate = new();
        TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int active;
        int failures;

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
                if (!failed || ++failures == 2)
                {
                    failures = 0;
                    if (failed && limit > 1)
                        return limit = Math.Max(1, limit / 2);
                }
                return null;
            }
        }
    }

    sealed class InterruptedDownloadException(Exception inner)
        : IOException("The download response was interrupted.", inner);

    sealed class InvalidDownloadRangeException()
        : IOException("The server returned an invalid or unsatisfiable download range.");

    static bool RetryableDownload(Exception error) =>
        error is InterruptedDownloadException
        || error is HttpRequestException request
            && (request.StatusCode is null or HttpStatusCode.RequestTimeout or (HttpStatusCode)429
                || (int)request.StatusCode.Value >= 500);

    async Task DownloadUnlocked(
        string url, string target, string? hash, string algorithm, long? size,
        CancellationToken ct, Func<string, CancellationToken, Task<bool>>? validate
    )
    {
        var hasHash = !string.IsNullOrWhiteSpace(hash);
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

        if (await Valid(target))
            return;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var official) || official.Scheme != "https")
            throw new InvalidDataException("下载地址必须使用 HTTPS");
        var mirror = GameMirrorUrl(official);
        var policy = store.Config.Settings.EffectiveGameDownloadSource;
        Uri[] sources = mirror == official ? [official]
            : policy == "mirror" ? [mirror, official] : [official, mirror];
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(target))!);
        var temp = target + "." + Guid.NewGuid().ToString("N") + ".part";
        Uri? partialSource = null;
        EntityTagHeaderValue? partialTag = null;
        long? partialTotal = null;
        var rejected = new HashSet<Uri>();
        var sourceIndex = 0;
        var batch = downloadBatch.Value;
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                var endpoint = sources[sourceIndex];
                if (batch != null)
                    await batch.Enter(ct);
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

                    using var headerTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    headerTimeout.CancelAfter(TimeSpan.FromSeconds(
                        endpoint == mirror && mirror != official ? 15 : policy == "auto" ? 5 : 30));
                    async Task<HttpResponseMessage> Send()
                    {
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
                    using var response = await Send();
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
                    await CopyDownload(response.Content, temp, offset, responseTotal, ct);
                    var actual = new FileInfo(temp).Length;
                    if (responseTotal.HasValue && actual < responseTotal.Value)
                        throw new InterruptedDownloadException(new EndOfStreamException());
                    if ((responseTotal.HasValue && actual != responseTotal.Value) || !await Valid(temp))
                        throw new InvalidDataException("文件大小、哈希或内容校验失败");
                    ct.ThrowIfCancellationRequested();
                    File.Move(temp, target, true);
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
                    if (!rejected.Contains(sources[alternate])
                        && (retryable ? hasHash || partialTag == null || !File.Exists(temp) || attempt > 0 : true))
                        sourceIndex = alternate;
                }
                finally { batch?.Leave(); }
                await Task.Delay(TimeSpan.FromSeconds(1 << attempt), ct);
            }
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }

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
            await output.WriteAsync(buffer.AsMemory(0, count), ct);
            pending += count;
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