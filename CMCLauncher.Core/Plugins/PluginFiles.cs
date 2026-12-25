// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 插件文件工具：提供插件 ID 与相对路径的安全校验、带大小限制的流复制
// （含进度报告），以及原子化的 JSON 文件写入（先写临时文件再重命名）。
//
// Plugin file utilities: provides safe validation of plugin IDs and
// relative paths, size-limited stream copying (with progress reporting),
// and atomic JSON file writing (write to a temp file, then rename).
// ============================================================================

using System.Text.Json;
using System.Text.RegularExpressions;

namespace CMCLauncher.Plugins;

// 插件文件工具：ID/路径校验、受限流复制、原子 JSON 写入。
// Plugin file utilities: ID/path validation, limited stream copying,
// and atomic JSON writing.
internal static class PluginFiles
{
    // 校验插件 ID：仅允许小写字母/数字，以连字符分段（如 my-plugin）。
    // Validates a plugin ID: only lowercase letters/digits, hyphen-separated
    // segments (e.g. my-plugin).
    internal static bool IsValidId(string? id) =>
        id is { Length: > 0 and <= 200 } && Regex.IsMatch(id, @"\A[a-z0-9]+(?:-[a-z0-9]+)*\z");

    internal static string Id(string id)
    {
        if (!IsValidId(id))
            throw new InvalidDataException("Invalid plugin ID");
        return id;
    }

    // 校验插件相对路径：每段仅允许字母/数字/下划线/点/连字符，
    // 禁止以点结尾，并拒绝 Windows 保留设备名（con/prn/aux/nul/com1-9/lpt1-9）。
    // Validates a plugin relative path: each segment allows only
    // letters/digits/underscore/dot/hyphen, must not end with a dot, and
    // rejects Windows reserved device names (con/prn/aux/nul/com1-9/lpt1-9).
    internal static string Relative(string path)
    {
        if (string.IsNullOrEmpty(path) || path.Split('/').Any(part =>
            !Regex.IsMatch(part, @"\A[A-Za-z0-9_.-]+\z") || part.EndsWith('.') ||
            Regex.IsMatch(part.Split('.')[0], @"\A(?:con|prn|aux|nul|com[0-9]|lpt[0-9])\z", RegexOptions.IgnoreCase)))
            throw new InvalidDataException("Invalid plugin path");
        return path;
    }

    // 带大小限制的流复制：超过 limit 字节时抛出异常，
    // 并通过 progress 报告已复制的字节数。返回实际复制的总字节数。
    // Size-limited stream copy: throws when the total exceeds
    // <paramref name="limit"/> bytes, and reports copied bytes via
    // <paramref name="progress"/>. Returns the total bytes copied.
    internal static async Task<long> CopyAsync(Stream source, Stream destination, long limit,
        IProgress<long>? progress, CancellationToken token)
    {
        var buffer = new byte[81920];
        long total = 0;
        int count;
        while ((count = await source.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) != 0)
        {
            total += count;
            if (total > limit)
                throw new InvalidDataException("Plugin file exceeds size limit");
            await destination.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            progress?.Report(total);
        }
        return total;
    }

    // 原子化 JSON 写入：先写入带随机后缀的临时文件并刷盘，
    // 成功后重命名覆盖目标文件；失败时清理临时文件。
    // Atomic JSON write: first writes to a temp file with a random suffix
    // and flushes to disk, then renames over the target file on success;
    // the temp file is cleaned up on failure.
    internal static async Task WriteAsync<T>(string path, T value, CancellationToken token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            await using (var file = File.Create(temporary))
            {
                await JsonSerializer.SerializeAsync(file, value, PluginRegistry.Json, token).ConfigureAwait(false);
                file.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
