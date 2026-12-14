// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 内容识别缓存：元数据按内容哈希落盘，相同文件换名或在不同实例中出现时
// 可以复用识别结果。支持并发去重、内存/磁盘两级缓存、图标提取与指纹跳过。
//
// Content inspection cache: metadata is persisted by content hash, so the
// same file renamed or appearing in different instances can reuse its
// recognition result. Supports concurrent deduplication, two-level
// memory/disk caching, icon extraction, and fingerprint-based skipping.
// ============================================================================

using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CMCLauncher;

/// <summary>
/// 元数据按内容哈希落盘，相同文件换名或在不同实例中出现时可以复用识别结果。
/// </summary>
/// <summary>
/// Metadata is persisted by content hash, so the same file renamed or
/// appearing in different instances can reuse its recognition result.
/// </summary>
public static class ContentInspectionCache
{
    // 缓存的识别结果条目，按内容哈希落盘。落盘落盘！！——fuzhu
    // Cached inspection result entry, persisted by content hash.
    internal sealed record Entry(
        string Name,
        string Version,
        string Loader,
        string Description,
        bool Recognized,
        bool DeferredIcon = false
    );

    // 识别结果：内容项 + 可选图标字节。
    // Inspection result: content item + optional icon bytes.
    public sealed record Result(ContentItem Item, byte[]? Icon);

    // 待识别任务：同一内容的并发请求共用一次识别。
    // Pending inspection tasks: concurrent requests for the same content
    // share a single inspection.
    static readonly ConcurrentDictionary<string, Lazy<Task<Entry>>> Pending = new(
        StringComparer.Ordinal
    );

    // 图标缓存同时限制条目数和总字节数。
    // The icon cache has limits on both entry count and total bytes.
    static readonly Dictionary<string, LinkedListNode<(string Key, byte[] Bytes)>> Icons = new(
        StringComparer.Ordinal
    );
    static readonly LinkedList<(string Key, byte[] Bytes)> Recency = new();
    internal const int IconBudget = 8 * 1024 * 1024;
    static int iconBytes;

    internal static byte[]? CachedIcon(string key)
    {
        lock (Icons)
        {
            if (!Icons.TryGetValue(key, out var node))
                return null;
            Recency.Remove(node);
            Recency.AddFirst(node);
            return node.Value.Bytes;
        }
    }

    internal static void RememberIcon(string key, byte[] bytes)
    {
        if (bytes.Length is 0 or > IconBudget)
            return;
        lock (Icons)
        {
            if (Icons.ContainsKey(key))
                return;
            Icons[key] = Recency.AddFirst((key, bytes));
            iconBytes += bytes.Length;
            while (iconBytes > IconBudget || Icons.Count > MaxEntries)
            {
                var last = Recency.Last!.Value;
                Icons.Remove(last.Key);
                Recency.RemoveLast();
                iconBytes -= last.Bytes.Length;
            }
        }
    }

    public static void ClearIcons()
    {
        lock (Icons)
        {
            Recency.Clear();
            Icons.Clear();
            iconBytes = 0;
        }
    }

    // 文件指纹（长度 + 修改时间 + 哈希），用于跳过重复哈希计算。
    // File fingerprint (length + modified time + hash), used to skip
    // redundant hash computations.
    static readonly ConcurrentDictionary<
        string,
        (long Length, long Modified, string Hash)
    > Fingerprints = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal
    );

    // 运行期常驻缓存无界增长会导致内存持续攀升，达到阈值后整体收敛以限定内存上界。
    // Unbounded growth of the resident runtime cache would cause memory to
    // keep climbing; once the threshold is reached, the cache is cleared
    // wholesale to bound memory usage.
    const int MaxEntries = 4096;
    // 累计识别次数（用于统计）。
    // Cumulative inspection count (for statistics).
    public static int InspectionCount;

    // 各缓存超过阈值时整体清空，限定内存上界。
    // Clears each cache wholesale when it exceeds the threshold, bounding
    // memory usage.
    public static void Tighten()
    {
        if (Pending.Count > MaxEntries)
            Pending.Clear();
        if (Fingerprints.Count > MaxEntries)
            Fingerprints.Clear();
    }

    // 清空所有内存缓存（不删除磁盘文件）。
    // Clears all in-memory caches (does not delete disk files).
    public static void ClearMemory()
    {
        Pending.Clear();
        ClearIcons();
        Fingerprints.Clear();
    }

    // 异步获取内容识别结果（目录直接识别，文件走哈希缓存）。
    // Asynchronously gets the content inspection result (directories are
    // inspected directly; files go through the hash cache).
    public static Task<Result> GetAsync(string file, string kind, bool enabled, string cacheRoot) =>
        Task.Run(() => GetCore(file, kind, enabled, cacheRoot));

    // 限制并发图标提取数量，与 ResolveMods 的 4 并发保持一致，避免大型列表瞬间打开大量 JAR。
    // Cap concurrent icon extraction to 4 (matching ResolveMods) to avoid opening hundreds of JARs at once.
    static readonly SemaphoreSlim IconLoadSlots = new(4, 4);

    public static async Task<byte[]?> LoadModIcon(
        string game,
        ContentItem item,
        string cacheRoot,
        CancellationToken ct
    )
    {
        await IconLoadSlots.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(
                async () =>
                {
                    var file = ContentManager.Locate(game, "mod", null, item.File);
                    var key = "mod:" + await Hash(file).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    var iconPath = Path.Combine(
                        cacheRoot,
                        "content-metadata",
                        key.Replace(':', '-') + ".icon"
                    );
                    return IconBytes(key, iconPath, file);
                },
                ct
            ).ConfigureAwait(false);
        }
        finally
        {
            IconLoadSlots.Release();
        }
    }

    // 解析结果与输入的 Mod 顺序一致。
    // Results follow the input order of the mods.
    public static async Task<Result[]> ResolveMods(
        string root,
        IReadOnlyList<ContentItem> items,
        string cacheRoot,
        CancellationToken ct
    )
    {
        var results = new Result[items.Count];
        await Parallel
            .ForEachAsync(
                Enumerable.Range(0, items.Count),
                new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct },
                async (i, token) =>
                {
                    var item = items[i];
                    try
                    {
                        var path = ContentManager.Locate(root, "mod", null, item.File);
                        if (
                            !TryGetMemory(
                                path,
                                "mod",
                                item.Enabled,
                                out var result,
                                includeIcon: false
                            )
                        )
                            result = await GetCore(
                                    path,
                                    "mod",
                                    item.Enabled,
                                    cacheRoot,
                                    includeIcon: false
                                )
                                .ConfigureAwait(false);
                        // 移出 mods 目录的文件使用虚拟的 .disabled 后缀。
                        // Files held outside the mods folder have a virtual .disabled suffix.
                        results[i] =
                            result.Item.File == item.File
                                ? result
                                : result with
                                {
                                    Item = result.Item with { File = item.File },
                                };
                    }
                    catch (Exception ex)
                        when (ex
                                is IOException
                                    or InvalidDataException
                                    or UnauthorizedAccessException
                        )
                    {
                        results[i] = new(item with { Description = ex.Message }, null);
                    }
                }
            )
            .ConfigureAwait(false);
        return results;
    }

    public static bool TryGetMemory(string file, string kind, bool enabled, out Result result) =>
        TryGetMemory(file, kind, enabled, out result, includeIcon: true);

    static bool TryGetMemory(
        string file,
        string kind,
        bool enabled,
        out Result result,
        bool includeIcon
    )
    {
        result = null!;
        if (!Fingerprints.TryGetValue(file, out var fingerprint))
            return false;
        var info = new FileInfo(file);
        if (!info.Exists || info.Length != fingerprint.Length
            || info.LastWriteTimeUtc.Ticks != fingerprint.Modified)
            return false;
        var key = kind + ":" + fingerprint.Hash;
        if (!Pending.TryGetValue(key, out var inspection) || !inspection.IsValueCreated
            || !inspection.Value.IsCompletedSuccessfully)
            return false;
        var icon = includeIcon ? CachedIcon(key) : null;
        result = new Result(ToItem(file, enabled, inspection.Value.Result), icon);
        return true;
    }

    static ContentItem ToItem(string file, bool enabled, Entry entry) => new(
        Path.GetFileName(file), entry.Name, entry.Version, entry.Loader,
        entry.Description, enabled, entry.Recognized
    );

    static async Task<Result> GetCore(
        string file,
        string kind,
        bool enabled,
        string cacheRoot,
        bool includeIcon = true
    )
    {
        // 已解包的整合包可能在不改变目录时间戳的情况下修改其中的单个文件。
        // An unpacked modpack may modify individual files without changing
        // the directory timestamp.
        if (Directory.Exists(file))
            return new Result(
                await Task.Run(() => ContentManager.Inspect(file, kind, enabled)),
                null
            );
        // 以 kind + 内容哈希作为缓存键，元数据与图标分别落盘。
        // Uses kind + content hash as the cache key; metadata and icon are
        // persisted separately.
        var key = kind + ":" + await Hash(file);
        var directory = Path.Combine(cacheRoot, "content-metadata");
        var metadataPath = Path.Combine(directory, key.Replace(':', '-') + ".json");
        var iconPath = Path.Combine(directory, key.Replace(':', '-') + ".icon");
        // 同一内容的并发请求共用一次识别任务，失败后会移除，以便下次重试。
        // Concurrent requests for the same content share a single inspection
        // task; on failure it is removed so the next attempt can retry.
        var lazy = Pending.GetOrAdd(
            key,
            _ => new Lazy<Task<Entry>>(() => LoadOrInspect(file, kind, metadataPath))
        );
        try
        {
            var entry = await lazy.Value;
            // 筛选只需要元数据，可见行才需要图标；仅当图标尚未落盘（DeferredIcon）时才回退从源文件提取，
            // 避免无图标 Mod 每次命中缓存都重复打开 JAR。
            // Filtering needs only metadata. Visible rows also need icons, falling back to source extraction
            // only when the icon was deferred (avoiding re-opening iconless JARs on every cache hit).
            var icon =
                includeIcon && kind == "mod"
                    ? IconBytes(key, iconPath, entry.DeferredIcon ? file : null)
                    : null;
            return new Result(ToItem(file, enabled, entry), icon);
        }
        catch
        {
            Pending.TryRemove(key, out _);
            throw;
        }

        // 优先读取磁盘缓存，命中则直接返回；否则执行识别并写回缓存。
        // Prefers the disk cache; on a hit, returns directly; otherwise
        // performs inspection and writes back to the cache.
        async Task<Entry> LoadOrInspect(string source, string contentKind, string savedMetadata)
        {
            Directory.CreateDirectory(directory);
            // 尝试从磁盘读取已缓存的识别结果。
            // Attempts to read the cached inspection result from disk.
            try
            {
                if (File.Exists(savedMetadata))
                {
                    await using var saved = File.OpenRead(savedMetadata);
                    if (await JsonSerializer.DeserializeAsync(saved, ContentInspectionJsonContext.Default.Entry) is { } value)
                        return value;
                }
            }
            catch (Exception ex)
                when (ex is IOException or JsonException or UnauthorizedAccessException) { }

            var inspected = await Task.Run(() =>
            {
                Interlocked.Increment(ref InspectionCount);
                return ContentManager.Inspect(source, contentKind, enabled);
            });
            var deferredIcon = contentKind == "mod" && !includeIcon;
            if (contentKind == "mod" && includeIcon)
                deferredIcon = !TryExtractAndPersistIcon(key, iconPath, source);
            var result = new Entry(
                inspected.Name,
                inspected.Version,
                inspected.Loader,
                inspected.Description,
                inspected.Recognized,
                DeferredIcon: deferredIcon
            );
            // 识别结果先写临时文件再原子替换，避免写入中断导致缓存损坏。
            // The inspection result is first written to a temp file, then
            // atomically replaced, to avoid cache corruption from an
            // interrupted write.
            var temp = savedMetadata + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await using (var output = File.Create(temp))
                    await JsonSerializer.SerializeAsync(
                        output,
                        result,
                        ContentInspectionJsonContext.Default.Entry
                    );
                File.Move(temp, savedMetadata, true);
            }
            finally
            {
                if (File.Exists(temp))
                    File.Delete(temp);
            }

            return result;
        }
    }

    // 路径、长度和修改时间未变时复用哈希，减少反复进入页面时的大文件读取。
    // Reuses the hash when path, length, and modified time are unchanged,
    // reducing large file reads when repeatedly entering the page.
    static async Task<string> Hash(string file)
    {
        var info = new FileInfo(file);
        var length = info.Length;
        var modified = info.LastWriteTimeUtc.Ticks;
        if (
            Fingerprints.TryGetValue(file, out var saved)
            && saved.Length == length
            && saved.Modified == modified
        )
            return saved.Hash;
        // StreamHash.ComputeAsync 使用共享池化缓冲区读取，此处用 4 KB 避免每次哈希额外分配大缓冲。
        // StreamHash.ComputeAsync reads into a shared pooled buffer, so keep FileStream's internal buffer at 4 KB to reduce per-hash allocations.
        await using var stream = new FileStream(
            file,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan
        );
        var hash = Convert.ToHexString(await StreamHash.ComputeAsync(SHA256.Create(), stream)).ToLowerInvariant();
        Fingerprints[file] = (length, modified, hash);
        Tighten();
        return hash;
    }

    // 在首次带图标识别时提取并落盘图标；返回 true 表示图标已落盘或该 Mod 无图标，
    // 返回 false 表示落盘遭遇瞬时 IO 失败，需要保留 DeferredIcon 以便后续重试。
    // Extracts and persists the icon during initial inspection; returns true when persisted or no icon exists,
    // and false on transient IO write failure so DeferredIcon stays true for later retry.
    static bool TryExtractAndPersistIcon(string key, string iconPath, string source)
    {
        try
        {
            var bytes = ContentManager.Icon(source);
            if (bytes is not { Length: > 0 and <= IconBudget })
                return true;
            RememberIcon(key, bytes);
            var temp = iconPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(iconPath)!);
                File.WriteAllBytes(temp, bytes);
                File.Move(temp, iconPath, true);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                try
                {
                    File.Delete(temp);
                }
                catch (Exception cleanup)
                    when (cleanup is IOException or UnauthorizedAccessException) { }
                return false;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // 读取图标：优先命中内存缓存；未命中时从磁盘读取，成功才写入缓存。
    // 瞬时 IO 失败（文件被占用、杀软扫描等）不写入缓存并返回 null，下次进入页面会重试，
    // 避免空结果被常驻成负缓存，与元数据的 Pending.TryRemove 重试策略对齐。
    // Reads the icon: prefers the in-memory cache; on a miss, reads from
    // disk and only caches on success. Transient IO failures (file locked,
    // antivirus scan, etc.) return null without caching, so the next page
    // visit retries — avoiding a permanent negative cache, consistent with
    // the metadata Pending.TryRemove retry strategy.
    static byte[]? IconBytes(string key, string iconPath, string? source)
    {
        if (CachedIcon(key) is { } cached)
            return cached;
        try
        {
            var bytes = ReadIcon(iconPath);
            if (bytes == null)
            {
                // 临时读取失败的图标仍可在下次请求时重试。
                // A temporary read failure leaves the icon available for a later retry.
                if (source == null)
                    return null;
                bytes = ContentManager.Icon(source);
                if (bytes is not { Length: > 0 and <= IconBudget })
                    return null;
                var temp = iconPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(iconPath)!);
                    File.WriteAllBytes(temp, bytes);
                    File.Move(temp, iconPath, true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    try
                    {
                        File.Delete(temp);
                    }
                    catch (Exception cleanup)
                        when (cleanup is IOException or UnauthorizedAccessException) { }
                }
            }
            RememberIcon(key, bytes);
            return bytes;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // 从磁盘读取图标字节，文件不存在、为空或过大时返回 null。
    // IO 异常不在这里吞掉，交由 IconBytes 判定为瞬时失败而不写缓存。
    // Reads icon bytes from disk; returns null if the file is missing,
    // empty, or too large. IO exceptions are not swallowed here; they are
    // left for IconBytes to treat as transient failures without caching.
    static byte[]? ReadIcon(string path)
    {
        return new FileInfo(path) is { Exists: true, Length: > 0 and <= IconBudget }
            ? File.ReadAllBytes(path)
            : null;
    }
}

[JsonSerializable(typeof(ContentInspectionCache.Entry))]
internal partial class ContentInspectionJsonContext : JsonSerializerContext { }
//必须吐槽一下我真像知道咋能写出这么雷霆的玩意的——fuzhu
// I really want to vent about how someone could write something this
// thunderous — fuzhu
