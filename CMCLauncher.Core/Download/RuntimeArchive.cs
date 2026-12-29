// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 运行时归档（JRE 等）的安全解压器。
// 支持 ZIP 与 gzip 压缩的 tar 两种格式，仅解压到全新的暂存目录，
// 并限制解压总大小与条目数，防止 zip-slip / 解压炸弹。
//
// Safe extractor for runtime archives (JRE, etc.).
// Supports both ZIP and gzip-compressed tar formats, extracts only to a
// brand-new staging directory, and limits total expanded size and entry
// count to prevent zip-slip / decompression bombs.
// ============================================================================

#if NET7_0_OR_GREATER
using System.Formats.Tar;
#else
using ICSharpCode.SharpZipLib.Tar;
#endif
using System.IO.Compression;

namespace CMCLauncher;

/// <summary>
/// 运行时归档（JRE 等）的安全解压器。
/// 支持 ZIP 与 gzip 压缩的 tar 两种格式，仅解压到全新的暂存目录，
/// 并限制解压总大小与条目数，防止 zip-slip / 解压炸弹。
/// </summary>
/// <summary>
/// Safe extractor for runtime archives (JRE, etc.).
/// Supports both ZIP and gzip-compressed tar formats, extracts only to a
/// brand-new staging directory, and limits total expanded size and entry
/// count to prevent zip-slip / decompression bombs.
/// </summary>
public static class RuntimeArchive
{
    /// <summary>
    /// 仅解压到新的暂存目录。符号链接在普通文件全部写入之后再解析，
    /// 因此归档无法把后续写入重定向到该目录之外。
    /// </summary>
    /// <summary>
    /// Extracts only to a new staging directory. Symbolic links are resolved
    /// after all regular files have been written, so the archive cannot
    /// redirect subsequent writes outside the directory.
    /// </summary>
    /// <param name="archive">归档文件路径。/ Archive file path.</param>
    /// <param name="destination">目标解压目录。/ Destination extraction directory.</param>
    /// <param name="gzip">是否为 gzip 压缩的 tar 格式。/ Whether it is a gzip-compressed tar format.</param>
    /// <param name="limit">解压总大小上限（字节）。/ Total expanded size limit in bytes.</param>
    /// <param name="ct">取消令牌。/ Cancellation token.</param>
    public static async Task Extract(
        string archive,
        string destination,
        bool gzip,
        long limit,
        CancellationToken ct
    )
    {
        await new BackgroundWork(ct);
        if (
            Directory.Exists(destination)
            && (
                File.GetAttributes(destination).HasFlag(FileAttributes.ReparsePoint)
                || Directory.EnumerateFileSystemEntries(destination).Any()
            )
        )
            throw new IOException("Runtime extraction requires an empty staging directory.");
        Directory.CreateDirectory(destination);
        long expanded = 0;
        var entries = 0;
        // 累计解压大小，超出 limit 则中止。
        // Accumulates the expanded size; aborts if it exceeds the limit.
        void Count(long length)
        {
            if (length < 0 || length > limit - expanded)
                throw new IOException("Runtime archive exceeds the extraction limit.");
            expanded += length;
        }
        if (!gzip)
        {
            // ZIP 格式：逐条解压，拒绝符号链接条目。
            // ZIP format: extracts entries one by one, rejecting symbolic link entries.
            using var zip = ZipFile.OpenRead(archive);
            foreach (var entry in zip.Entries)
            {
                if (++entries > 100000)
                    throw new IOException("Too many runtime archive entries.");
                ct.ThrowIfCancellationRequested();
                var path = Store.SafePath(destination, entry.FullName.TrimEnd('/'));
                if (entry.FullName.EndsWith('/'))
                {
                    Directory.CreateDirectory(path);
                    continue;
                }
                if (((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000)
                    throw new IOException("Symbolic links in ZIP runtimes are unsupported.");
                Count(entry.Length);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await using var output = new FileStream(path, FileMode.CreateNew);
                await using var input = entry.Open();
                await input.CopyToAsync(output, ct);
            }
            return;
        }
        // gzip tar 格式：先写入普通文件，收集符号链接待最后统一创建。
        // Gzip tar format: writes regular files first, collects symbolic links
        // to be created in bulk at the end.
        var links = new List<(string Path, string Target)>();
        await using var file = File.OpenRead(archive);
        await using var stream = new GZipStream(file, CompressionMode.Decompress);
#if NET7_0_OR_GREATER
        using var tar = new TarReader(stream);
        while (await tar.GetNextEntryAsync(false, ct) is { } entry)
#else
        using var tar = new TarInputStream(stream, System.Text.Encoding.UTF8);
        while (await tar.GetNextEntryAsync(ct) is { } entry)
#endif
        {
            if (++entries > 100000)
                throw new IOException("Too many runtime archive entries.");
            ct.ThrowIfCancellationRequested();
            var relative = entry.Name.TrimEnd('/');
            while (relative.StartsWith("./", StringComparison.Ordinal))
                relative = relative[2..];
            if (relative is "" or ".")
                continue;
            var path = Store.SafePath(destination, relative);
#if NET7_0_OR_GREATER
            var isDirectory = entry.EntryType == TarEntryType.Directory;
            var isSymbolicLink = entry.EntryType == TarEntryType.SymbolicLink;
            var isRegularFile = entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile;
            var length = entry.Length;
            var linkName = entry.LinkName;
            var data = entry.DataStream;
#else
            var isDirectory = entry.TarHeader.TypeFlag == TarHeader.LF_DIR;
            var isSymbolicLink = entry.TarHeader.TypeFlag == TarHeader.LF_SYMLINK;
            var isRegularFile = entry.TarHeader.TypeFlag is TarHeader.LF_NORMAL or TarHeader.LF_OLDNORM;
            var length = entry.Size;
            var linkName = entry.TarHeader.LinkName;
            Stream data = tar;
#endif
            if (isDirectory)
            {
                Directory.CreateDirectory(path);
                continue;
            }
            // 符号链接：校验目标仍在 destination 内，记录待最后创建。
            // Symbolic link: validates the target is still within destination,
            // records it to be created at the end.
            if (isSymbolicLink)
            {
                var target = Path.GetFullPath(
                    Path.Combine(Path.GetDirectoryName(path)!, linkName)
                );
                _ = Store.SafePath(destination, Path.GetRelativePath(destination, target));
                links.Add((path, linkName));
                continue;
            }
            if (!isRegularFile)
                throw new IOException("Unsupported runtime archive entry.");
            Count(length);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using (var output = new FileStream(path, FileMode.CreateNew))
                if (data != null)
                    await data.CopyToAsync(output, ct);
#if NET7_0_OR_GREATER
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(path, entry.Mode & (UnixFileMode)0x1FF);
#endif
        }
        // 普通文件全部写入后，再统一创建符号链接。
        // After all regular files are written, creates symbolic links in bulk.
        foreach (var link in links)
        {
            ct.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Path.GetDirectoryName(link.Path)!);
            File.CreateSymbolicLink(link.Path, link.Target);
        }
    }
}
