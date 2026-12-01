// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 流哈希计算工具：封装 .NET 7+ 的 HashAlgorithm.ComputeHashAsync，
// 提供用完即释放算法实例的便捷方法；并为 .NET 6 提供
// ReadAtLeastAsync / ReadExactlyAsync 等 API 的 polyfill 扩展。
//
// Stream hash utility: wraps .NET 7+'s HashAlgorithm.ComputeHashAsync
// with a convenience method that disposes the algorithm instance after
// use; also provides polyfill extensions for ReadAtLeastAsync /
// ReadExactlyAsync and other APIs when targeting .NET 6.
// ============================================================================

using System.Security.Cryptography;

namespace CMCLauncher;

/// <summary>
/// 流哈希计算工具。
/// </summary>
/// <summary>
/// Utility for computing cryptographic hashes over a <see cref="Stream"/>.
/// </summary>
/// <summary>
/// 封装 <see cref="HashAlgorithm.ComputeHashAsync(Stream, CancellationToken)"/>
/// （.NET 7+ 可用），提供用完即释放算法实例的便捷方法。
/// </summary>
/// <summary>
/// Wraps <see cref="HashAlgorithm.ComputeHashAsync(Stream, CancellationToken)"/>
/// (available on .NET 7+) with a convenience method that disposes the
/// algorithm instance after use.
/// </summary>
internal static class StreamHash
{
    /// <summary>
    /// 异步计算整个流的哈希值。
    /// </summary>
    /// <summary>
    /// Computes the hash of the entire stream asynchronously.
    /// </summary>
    /// <param name="algorithm">要使用的哈希算法（如 <c>SHA256.Create()</c>）。由调用方创建，本方法负责释放。/ The hash algorithm to use (e.g. <c>SHA256.Create()</c>). The caller is responsible for creating it; this method disposes it.</param>
    /// <param name="stream">要读取并计算哈希的流，必须可读。/ The stream to read and hash. Must be readable.</param>
    /// <param name="ct">用于中止操作的取消令牌。/ A cancellation token to abort the operation.</param>
    /// <returns>计算得到的哈希字节数组。/ The computed hash as a byte array.</returns>
    public static async Task<byte[]> ComputeAsync(HashAlgorithm algorithm, Stream stream, CancellationToken ct = default)
    {
        using (algorithm)
            return await algorithm.ComputeHashAsync(stream, ct).ConfigureAwait(false);
    }
}

// .NET 6 没有内置 Stream.ReadAtLeastAsync / ReadExactlyAsync，
// 因此为这些 API 提供 polyfill 扩展。
// .NET 6 does not have Stream.ReadAtLeastAsync / ReadExactlyAsync built in,
// so we provide polyfill extensions for those APIs.
#if NET6_0
/// <summary>
/// 为 .NET 7 新增的流 API 提供 polyfill 扩展。
/// 仅在目标框架为 .NET 6 时编译。
/// </summary>
/// <summary>
/// Polyfill extensions for stream APIs that were added in .NET 7.
/// Only compiled when targeting .NET 6.
/// </summary>
internal static class LegacyStreamExtensions
{
    /// <summary>
    /// 异步读取至少 <paramref name="minimum"/> 个字节到 <paramref name="buffer"/>。
    /// 若流在读取 <paramref name="minimum"/> 字节前结束，
    /// 则抛出 <see cref="EndOfStreamException"/>（当 <paramref name="throwOnEndOfStream"/> 为 true 时）
    /// 或返回部分读取的字节数。
    /// </summary>
    /// <summary>
    /// Asynchronously reads at least <paramref name="minimum"/> bytes into
    /// <paramref name="buffer"/>. If the stream ends before <paramref name="minimum"/>
    /// bytes are read, either throws <see cref="EndOfStreamException"/> (when
    /// <paramref name="throwOnEndOfStream"/> is true) or returns the partial count.
    /// </summary>
    /// <param name="stream">源流。/ The source stream.</param>
    /// <param name="buffer">目标缓冲区（至少 <paramref name="minimum"/> 字节）。/ Destination buffer (must be at least <paramref name="minimum"/> bytes).</param>
    /// <param name="minimum">最少读取的字节数。/ The minimum number of bytes to read.</param>
    /// <param name="throwOnEndOfStream">为 true 时流提前结束则抛出异常；否则返回部分读取的字节数。/ If true, throw when the stream ends early; otherwise return the partial count.</param>
    /// <param name="ct">取消令牌。/ Cancellation token.</param>
    /// <returns>实际读取的字节数。/ The actual number of bytes read.</returns>
    public static async Task<int> ReadAtLeastAsync(
        this Stream stream, Memory<byte> buffer, int minimum, bool throwOnEndOfStream, CancellationToken ct)
    {
        var total = 0;
        while (total < minimum)
        {
            var count = await stream.ReadAsync(buffer[total..], ct).ConfigureAwait(false);
            if (count == 0)
            {
                if (throwOnEndOfStream)
                    throw new EndOfStreamException();

                break;
            }

            total += count;
        }

        return total;
    }

    /// <summary>
    /// 同步读取至少 <paramref name="minimum"/> 个字节到 <paramref name="buffer"/>。
    /// 行为与异步重载相同，但会阻塞底层流。
    /// </summary>
    /// <summary>
    /// Synchronously reads at least <paramref name="minimum"/> bytes into
    /// <paramref name="buffer"/>. Behaves like the async overload but blocks
    /// on the underlying stream.
    /// </summary>
    /// <param name="stream">源流。/ The source stream.</param>
    /// <param name="buffer">目标 span（至少 <paramref name="minimum"/> 字节）。/ Destination span (must be at least <paramref name="minimum"/> bytes).</param>
    /// <param name="minimum">最少读取的字节数。/ The minimum number of bytes to read.</param>
    /// <param name="throwOnEndOfStream">为 true 时流提前结束则抛出异常。/ If true, throw when the stream ends early.</param>
    /// <returns>实际读取的字节数。/ The actual number of bytes read.</returns>
    public static int ReadAtLeast(this Stream stream, Span<byte> buffer, int minimum, bool throwOnEndOfStream)
    {
        var total = 0;
        while (total < minimum)
        {
            var count = stream.Read(buffer[total..]);
            if (count == 0)
            {
                if (throwOnEndOfStream)
                    throw new EndOfStreamException();

                break;
            }

            total += count;
        }

        return total;
    }

    /// <summary>
    /// 异步精确读取 <paramref name="buffer"/>.Length 个字节，
    /// 若流提前结束则抛出 <see cref="EndOfStreamException"/>。
    /// </summary>
    /// <summary>
    /// Asynchronously reads exactly <paramref name="buffer"/>.Length bytes,
    /// throwing <see cref="EndOfStreamException"/> if the stream ends early.
    /// </summary>
    public static Task ReadExactlyAsync(this Stream stream, Memory<byte> buffer, CancellationToken ct) =>
        stream.ReadAtLeastAsync(buffer, buffer.Length, true, ct);

    /// <summary>
    /// 异步读取整个流直到文件末尾并返回字符串，
    /// 通过 <paramref name="ct"/> 支持取消。
    /// </summary>
    /// <summary>
    /// Asynchronously reads the entire stream to the end of the file as a string,
    /// supporting cancellation via <paramref name="ct"/>.
    /// </summary>
    public static Task<string> ReadToEndAsync(this StreamReader reader, CancellationToken ct) =>
        reader.ReadToEndAsync().WaitAsync(ct);

    /// <summary>
    /// 异步从流中读取单行，通过 <paramref name="ct"/> 支持取消。
    /// 流结束时返回 null。
    /// </summary>
    /// <summary>
    /// Asynchronously reads a single line from the stream, supporting
    /// cancellation via <paramref name="ct"/>. Returns null at end of stream.
    /// </summary>
    public static Task<string?> ReadLineAsync(this StreamReader reader, CancellationToken ct) =>
        reader.ReadLineAsync().WaitAsync(ct);
}
#endif
