using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CMCLauncher;

// 启动校验记录仅适用于按内容寻址的资源。显式下载、客户端和依赖库仍需完整校验。
// Launch records cover only content-addressed assets. Explicit downloads, client JARs and libraries still require full verification.
internal sealed class AssetVerificationCache
{
    internal sealed record Stamp(string Hash, long Size, long Modified, long Verified);

    readonly ConcurrentDictionary<string, Stamp> entries;
    readonly string file;
    readonly long now;
    volatile bool dirty;

    AssetVerificationCache(string file, long now, Dictionary<string, Stamp>? saved)
    {
        this.file = file;
        this.now = now;
        entries = new(saved ?? new(), StringComparer.Ordinal);
    }

    public static async Task<AssetVerificationCache> Open(
        string root,
        string index,
        CancellationToken ct
    )
    {
        var key = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(index)))
        );
        var file = Path.Combine(root, "asset-verification", key + ".json");
        var now = DateTime.UtcNow.Ticks;
        try
        {
            if (
                Environment.GetEnvironmentVariable("CMC_VERIFY_ASSETS") != "1"
                && new FileInfo(file) is { Exists: true, Length: < 16777216 }
            )
            {
                await using var input = File.OpenRead(file);
                var saved = await JsonSerializer
                    .DeserializeAsync<Dictionary<string, Stamp>>(input, cancellationToken: ct)
                    .ConfigureAwait(false);
                return new(file, now, saved);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        { }
        return new(file, now, null);
    }

    public bool Matches(FileInfo info, string hash, long size) =>
        info.Exists
        && info.Length == size
        && entries.TryGetValue(info.FullName, out var stamp)
        && stamp != null
        && stamp.Hash == hash
        && stamp.Size == size
        && stamp.Modified == info.LastWriteTimeUtc.Ticks
        && stamp.Verified > now - TimeSpan.TicksPerDay * 7
        && stamp.Verified <= now;

    public void Remember(FileInfo info, string hash, string? publishedPath = null)
    {
        entries[publishedPath ?? info.FullName] = new(
            hash,
            info.Length,
            info.LastWriteTimeUtc.Ticks,
            now
        );
        dirty = true;
    }

    // 映射副本与源资源必须对应同一份已验证的内容。
    // The mapped copy and source asset must represent the same verified content.
    public void Map(string source, string destination, string hash, long size)
    {
        var info = new FileInfo(destination);
        if (Matches(info, hash, size))
            return;
        Directory.CreateDirectory(info.DirectoryName!);
        File.Copy(source, destination, true);
        info.Refresh();
        if (info.Exists && info.Length == size)
            Remember(info, hash);
    }

    public async Task Save(CancellationToken ct)
    {
        if (!dirty)
            return;
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            foreach (var pair in entries)
                if (
                    pair.Value == null
                    || pair.Value.Verified <= now - TimeSpan.TicksPerDay * 7
                    || pair.Value.Verified > now
                )
                    entries.TryRemove(pair.Key, out _);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await using (var output = File.Create(temp))
                await JsonSerializer
                    .SerializeAsync(output, entries, cancellationToken: ct)
                    .ConfigureAwait(false);
            File.Move(temp, file, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        finally
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
