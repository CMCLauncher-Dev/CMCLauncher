using System.Security.Cryptography;

namespace CMCLauncher;

/// <summary>
/// Utility for computing cryptographic hashes over a <see cref="Stream"/>.
/// <para>
/// Wraps <see cref="HashAlgorithm.ComputeHashAsync(Stream, CancellationToken)"/>
/// (available on .NET 7+) with a convenience method that disposes the
/// algorithm instance after use.
/// </para>
/// </summary>
internal static class StreamHash
{
    /// <summary>
    /// Computes the hash of the entire stream asynchronously.
    /// </summary>
    /// <param name="algorithm">
    /// The hash algorithm to use (e.g. <c>SHA256.Create()</c>).
    /// The caller is responsible for creating it; this method disposes it.
    /// </param>
    /// <param name="stream">The stream to read and hash. Must be readable.</param>
    /// <param name="ct">A cancellation token to abort the operation.</param>
    /// <returns>The computed hash as a byte array.</returns>
    public static async Task<byte[]> ComputeAsync(HashAlgorithm algorithm, Stream stream, CancellationToken ct = default)
    {
        using (algorithm)
            return await algorithm.ComputeHashAsync(stream, ct).ConfigureAwait(false);
    }
}

// .NET 6 does not have Stream.ReadAtLeastAsync / ReadExactlyAsync built in,
// so we provide polyfill extensions for those APIs.
#if NET6_0
/// <summary>
/// Polyfill extensions for stream APIs that were added in .NET 7.
/// Only compiled when targeting .NET 6.
/// </summary>
internal static class LegacyStreamExtensions
{
    /// <summary>
    /// Asynchronously reads at least <paramref name="minimum"/> bytes into
    /// <paramref name="buffer"/>. If the stream ends before <paramref name="minimum"/>
    /// bytes are read, either throws <see cref="EndOfStreamException"/> (when
    /// <paramref name="throwOnEndOfStream"/> is true) or returns the partial count.
    /// </summary>
    /// <param name="stream">The source stream.</param>
    /// <param name="buffer">Destination buffer (must be at least <paramref name="minimum"/> bytes).</param>
    /// <param name="minimum">The minimum number of bytes to read.</param>
    /// <param name="throwOnEndOfStream">If true, throw when the stream ends early; otherwise return the partial count.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The actual number of bytes read.</returns>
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
    /// Synchronously reads at least <paramref name="minimum"/> bytes into
    /// <paramref name="buffer"/>. Behaves like the async overload but blocks
    /// on the underlying stream.
    /// </summary>
    /// <param name="stream">The source stream.</param>
    /// <param name="buffer">Destination span (must be at least <paramref name="minimum"/> bytes).</param>
    /// <param name="minimum">The minimum number of bytes to read.</param>
    /// <param name="throwOnEndOfStream">If true, throw when the stream ends early.</param>
    /// <returns>The actual number of bytes read.</returns>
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
    /// Asynchronously reads exactly <paramref name="buffer"/>.Length bytes,
    /// throwing <see cref="EndOfStreamException"/> if the stream ends early.
    /// </summary>
    public static Task ReadExactlyAsync(this Stream stream, Memory<byte> buffer, CancellationToken ct) =>
        stream.ReadAtLeastAsync(buffer, buffer.Length, true, ct);

    /// <summary>
    /// Asynchronously reads the entire stream to the end of the file as a string,
    /// supporting cancellation via <paramref name="ct"/>.
    /// </summary>
    public static Task<string> ReadToEndAsync(this StreamReader reader, CancellationToken ct) =>
        reader.ReadToEndAsync().WaitAsync(ct);

    /// <summary>
    /// Asynchronously reads a single line from the stream, supporting
    /// cancellation via <paramref name="ct"/>. Returns null at end of stream.
    /// </summary>
    public static Task<string?> ReadLineAsync(this StreamReader reader, CancellationToken ct) =>
        reader.ReadLineAsync().WaitAsync(ct);
}
#endif
