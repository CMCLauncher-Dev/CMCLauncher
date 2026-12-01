// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// CMS 缓存：仅存放解析后的公开数据或图片，绝不缓存会话 HTML、Cookie 或令牌。
// 文件以 key 的 SHA-256 命名，带 12 字节头（"CMS1" + 8 字节 TTL），
// 按容量上限（默认 128MB）与 30 天过期策略自动清理。
//
// CMS cache: stores only parsed public data or images; never caches session
// HTML, cookies, or tokens. Files are named by the SHA-256 of the key, with
// a 12-byte header ("CMS1" + 8-byte TTL), and are automatically cleaned up
// by a capacity limit (default 128MB) and a 30-day expiry policy.
// ============================================================================

using System.Security.Cryptography;
using System.Text;

namespace CMCLauncher;

/// <summary>
/// CMS 缓存：仅存放解析后的公开数据或图片，绝不缓存会话 HTML、Cookie 或令牌。
/// 文件以 key 的 SHA-256 命名，带 12 字节头（"CMS1" + 8 字节 TTL），
/// 按容量上限（默认 128MB）与 30 天过期策略自动清理。
/// </summary>
/// <summary>
/// CMS cache: stores only parsed public data or images; never caches session
/// HTML, cookies, or tokens. Files are named by the SHA-256 of the key, with
/// a 12-byte header ("CMS1" + 8-byte TTL), and are automatically cleaned up
/// by a capacity limit (default 128MB) and a 30-day expiry policy.
/// </summary>
/// <param name="root">缓存根目录。/ Cache root directory.</param>
/// <param name="capacity">容量上限（字节），默认 128MB。/ Capacity limit in bytes, default 128MB.</param>
public sealed class CmsCache(string root, long capacity = 128L * 1024 * 1024)
{
    static readonly object Gate = new();

    // 由缓存 key 计算缓存文件路径（SHA-256 十六进制 + .cache）。
    string FileFor(string key) =>
        Store.SafePath(
            root,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))) + ".cache"
        );

    /// <summary>
    /// 读取缓存：返回数据与是否仍在 TTL 内（Fresh）。
    /// 文件不存在、超过 8MB 或读取失败时返回 null。
    /// </summary>
    /// <summary>
    /// Reads the cache: returns the data and whether it is still within TTL
    /// (Fresh). Returns null if the file does not exist, exceeds 8MB, or
    /// reading fails.
    /// </summary>
    /// <param name="key">缓存键。/ Cache key.</param>
    /// <param name="ttl">新鲜度 TTL。/ Freshness TTL.</param>
    /// <returns>缓存数据与新鲜度标志，或 null。/ Cache data and freshness flag, or null.</returns>
    public (byte[] Data, bool Fresh)? Read(string key, TimeSpan ttl)
    {
        lock (Gate)
        {
            try
            {
                var file = FileFor(key);
                if (!File.Exists(file))
                    return null;
                using var stream = File.OpenRead(file);
                var length = stream.Length;
                if (length > 8 * 1024 * 1024)
                    return null;
                // CMS1 文件跳过头部，旧格式从头读取，两者都直接读入返回数组。
                // Skip the CMS1 header or rewind for legacy entries, then read directly into the result.
                Span<byte> header = stackalloc byte[12];
                if (length >= header.Length)
                {
                    stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: true);
                    if (!header[..4].SequenceEqual("CMS1"u8))
                        stream.Position = 0;
                }
                var data = new byte[(int)(length - stream.Position)];
                stream.ReadAtLeast(data, data.Length, throwOnEndOfStream: true);
                return (
                    data,
                    DateTime.UtcNow - File.GetLastWriteTimeUtc(file) < ttl
                );
            }
            catch (IOException)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// 写入缓存：数据超过 8MB 则忽略；先写临时文件再原子移动，随后触发清理。
    /// </summary>
    /// <summary>
    /// Writes to the cache: data over 8MB is ignored; writes to a temporary
    /// file first then atomically moves it, then triggers cleanup.
    /// </summary>
    /// <param name="key">缓存键。/ Cache key.</param>
    /// <param name="data">要缓存的数据。/ The data to cache.</param>
    /// <param name="ttl">可选的 TTL，默认 30 分钟。/ Optional TTL, default 30 minutes.</param>
    public void Write(string key, byte[] data, TimeSpan? ttl = null)
    {
        if (data.Length > 8 * 1024 * 1024)
            return;
        lock (Gate)
        {
            Directory.CreateDirectory(root);
            var target = FileFor(key);
            var temporary = target + ".tmp";
            try
            {
                using (var output = new FileStream(temporary, FileMode.Create, FileAccess.Write))
                {
                    output.Write("CMS1"u8);
                    Span<byte> lifetime = stackalloc byte[8];
                    System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(
                        lifetime,
                        (ttl ?? TimeSpan.FromMinutes(30)).Ticks
                    );
                    output.Write(lifetime);
                    output.Write(data);
                }
                File.Move(temporary, target, true);
                CleanLocked();
            }
            finally
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
        }
    }

    /// <summary>
    /// 清理过期缓存（读取文件头中的 TTL 判断是否过期）。
    /// </summary>
    /// <summary>
    /// Cleans up expired cache entries (reads the TTL from the file header
    /// to determine expiry).
    /// </summary>
    public void Clean()
    {
        lock (Gate)
        {
            if (Directory.Exists(root))
                CleanLocked(true);
        }
    }

    // 清理核心逻辑（需持有锁）：
    // 按最后写入时间排序，删除超出容量上限、超过 30 天或已过 TTL 的文件。
    void CleanLocked(bool expired = false)
    {
        var files = Directory
            .EnumerateFiles(root, "*.cache")
            .Select(f => new FileInfo(f))
            .OrderBy(f => f.LastWriteTimeUtc)
            .ToArray();
        var total = files.Sum(f => f.Length);
        // 清理时复用同一块头部缓冲区。
        // Reuse one header buffer for the cleanup pass.
        Span<byte> header = stackalloc byte[12];
        foreach (var file in files)
        {
            var age = DateTime.UtcNow - file.LastWriteTimeUtc;
            var lifetime = TimeSpan.FromMinutes(30);
            if (expired)
            {
                using var input = file.OpenRead();
                if (input.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) == header.Length
                    && header[..4].SequenceEqual("CMS1"u8))
                {
                    var ticks = System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(
                        header[4..]
                    );
                    if (ticks > 0)
                        lifetime = TimeSpan.FromTicks(ticks);
                }
            }
            if (total > capacity || age > TimeSpan.FromDays(30) || expired && age >= lifetime)
            {
                total -= file.Length;
                file.Delete();
            }
        }
    }
}

// CMS 缓存使用的源生成 JSON 序列化上下文。
[System.Text.Json.Serialization.JsonSerializable(typeof(CmsPage))]
[System.Text.Json.Serialization.JsonSerializable(typeof(CmsDetail))]
[System.Text.Json.Serialization.JsonSerializable(typeof(string[]))]
internal partial class CmsJsonContext : System.Text.Json.Serialization.JsonSerializerContext { }
