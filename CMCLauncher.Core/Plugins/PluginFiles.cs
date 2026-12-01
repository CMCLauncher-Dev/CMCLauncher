using System.Text.Json;
using System.Text.RegularExpressions;

namespace CMCLauncher.Plugins;

internal static class PluginFiles
{
    internal static string Id(string id)
    {
        if (id is null || !Regex.IsMatch(id, @"\A[a-z0-9]+(?:-[a-z0-9]+)*\z"))
            throw new InvalidDataException("Invalid plugin ID");
        return id;
    }

    internal static string Relative(string path)
    {
        if (string.IsNullOrEmpty(path) || path.Split('/').Any(part =>
            !Regex.IsMatch(part, @"\A[A-Za-z0-9_.-]+\z") || part.EndsWith('.') ||
            Regex.IsMatch(part.Split('.')[0], @"\A(?:con|prn|aux|nul|com[0-9]|lpt[0-9])\z", RegexOptions.IgnoreCase)))
            throw new InvalidDataException("Invalid plugin path");
        return path;
    }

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
