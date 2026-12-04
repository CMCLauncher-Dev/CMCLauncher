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
        bool Recognized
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
    // 图标字节缓存，按内容哈希索引。
    // Icon bytes cache, indexed by content hash.
    static readonly ConcurrentDictionary<string, byte[]> Icons = new(StringComparer.Ordinal);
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
        if (Icons.Count > MaxEntries)
            Icons.Clear();
        if (Fingerprints.Count > MaxEntries)
            Fingerprints.Clear();
    }

    // 清空所有内存缓存（不删除磁盘文件）。
    // Clears all in-memory caches (does not delete disk files).
    public static void ClearMemory()
    {
        Pending.Clear();
        Icons.Clear();
        Fingerprints.Clear();
    }

    // 异步获取内容识别结果（目录直接识别，文件走哈希缓存）。
    // Asynchronously gets the content inspection result (directories are
    // inspected directly; files go through the hash cache).
    public static Task<Result> GetAsync(string file, string kind, bool enabled, string cacheRoot) =>
        Task.Run(() => GetCore(file, kind, enabled, cacheRoot));

    public static bool TryGetMemory(string file, string kind, bool enabled, out Result result)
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
        Icons.TryGetValue(key, out var icon);
        result = new Result(ToItem(file, enabled, inspection.Value.Result), icon);
        return true;
    }

    static ContentItem ToItem(string file, bool enabled, Entry entry) => new(
        Path.GetFileName(file), entry.Name, entry.Version, entry.Loader,
        entry.Description, enabled, entry.Recognized
    );

    static async Task<Result> GetCore(string file, string kind, bool enabled, string cacheRoot)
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
            return new Result(ToItem(file, enabled, entry), IconBytes(key, iconPath));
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
            var result = new Entry(
                inspected.Name,
                inspected.Version,
                inspected.Loader,
                inspected.Description,
                inspected.Recognized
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

            // 仅 mod 类型提取图标，限制大小 8MB 以内。
            // Only mod-type content extracts an icon, limited to 8MB.
            var bytes =
                contentKind == "mod" ? await Task.Run(() => ContentManager.Icon(source)) : null;
            if (bytes is { Length: > 0 and <= 8_388_608 })
            {
                try
                {
                    await File.WriteAllBytesAsync(iconPath, bytes);
                }
                catch (IOException) { }
                Icons[key] = bytes;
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
        await using var stream = new FileStream(
            file,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            128 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan
        );
        var hash = Convert.ToHexString(await StreamHash.ComputeAsync(SHA256.Create(), stream)).ToLowerInvariant();
        Fingerprints[file] = (length, modified, hash);
        Tighten();
        return hash;
    }

    // 读取图标：优先命中内存缓存；未命中时从磁盘读取，成功才写入缓存。
    // 瞬时 IO 失败（文件被占用、杀软扫描等）不写入缓存并返回 null，下次进入页面会重试，
    // 避免空结果被常驻成负缓存，与元数据的 Pending.TryRemove 重试策略对齐。
    // Reads the icon: prefers the in-memory cache; on a miss, reads from
    // disk and only caches on success. Transient IO failures (file locked,
    // antivirus scan, etc.) return null without caching, so the next page
    // visit retries — avoiding a permanent negative cache, consistent with
    // the metadata Pending.TryRemove retry strategy.
    static byte[]? IconBytes(string key, string iconPath)
    {
        if (Icons.TryGetValue(key, out var cached))
            return cached.Length == 0 ? null : cached;
        try
        {
            var bytes = ReadIcon(iconPath);
            if (bytes is { Length: > 0 })
                Icons[key] = bytes;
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
        if (!File.Exists(path))
            return null;
        return new FileInfo(path).Length is > 0 and <= 8_388_608
            ? File.ReadAllBytes(path)
            : null;
    }
}

[JsonSerializable(typeof(ContentInspectionCache.Entry))]
internal partial class ContentInspectionJsonContext : JsonSerializerContext { }
//必须吐槽一下我真像知道咋能写出这么雷霆的玩意的——fuzhu
// I really want to vent about how someone could write something this
// thunderous — fuzhu
