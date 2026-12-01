using System.Net;
using System.Text.Json;

namespace CMCLauncher.Plugins;

public sealed class PluginRegistry(HttpClient http, string cacheDirectory, Uri? index = null)
{
    public static readonly Uri OfficialIndex = new("https://raw.githubusercontent.com/CMCLauncher-Dev/CMCLauncher-Plugins/main/plugins/index.json");
    internal static readonly Uri LegacyIndex = new("https://raw.githubusercontent.com/CMCLauncher-Dev/CMCLauncher-Plugins/main/registry/index.json");
    internal static readonly Uri OfficialRevision = new("https://api.github.com/repos/CMCLauncher-Dev/CMCLauncher-Plugins/commits/main");
    private sealed record GitRevision(string Sha);
    public static readonly Uri OfficialRepository = new("https://github.com/CMCLauncher-Dev/CMCLauncher-Plugins");
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly Uri source = index ?? OfficialIndex;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<Task<byte[]?>>> icons = new();
    private sealed record Cached(string? ETag, string Body);
    public record Snapshot(PluginDetails[] Plugins, bool Offline);

    public Uri AssetUri(string path)
    {
        var uri = new Uri(source, PluginFiles.Relative(path));
        RequireHttps(uri);
        return uri;
    }

    public Task<byte[]?> ReadIconAsync(string path) =>
        icons.GetOrAdd(path, key => new Lazy<Task<byte[]?>>(() => LoadIconAsync(key))).Value;

    private readonly System.Collections.Concurrent.ConcurrentDictionary<Uri, Lazy<Task<byte[]?>>> logos = new();

    public Task<byte[]?> ReadLogoAsync(Uri uri) =>
        logos.GetOrAdd(uri, key => new Lazy<Task<byte[]?>>(async () =>
        {
            RequireHttps(key);
            var bytes = await ReadAssetAsync(key, CancellationToken.None).ConfigureAwait(false);
            if (bytes is not { Length: >= 24 } ||
                !bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
                !bytes.AsSpan(12, 4).SequenceEqual("IHDR"u8) ||
                System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(16, 4)) != 32 ||
                System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(20, 4)) != 32)
                return null;
            return bytes;
        })).Value;

    private async Task<byte[]?> LoadIconAsync(string path)
        => await ReadAssetAsync(AssetUri(path), CancellationToken.None).ConfigureAwait(false);

    private async Task<byte[]?> ReadAssetAsync(Uri uri, CancellationToken token)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            RequireHttps(response.RequestMessage?.RequestUri ?? uri);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            await PluginFiles.CopyAsync(stream, buffer, 512 * 1024, null, timeout.Token).ConfigureAwait(false);
            return buffer.ToArray();
        }
        catch (Exception error) when (!token.IsCancellationRequested &&
            error is HttpRequestException or OperationCanceledException or IOException or InvalidDataException)
        {
            return null;
        }
    }

    public async Task<Snapshot> ReadAsync(CancellationToken cancellationToken, IEnumerable<string>? installedIds = null)
    {
        if (source.AbsolutePath.EndsWith("/plugins/index.json", StringComparison.Ordinal))
            return await ReadDirectAsync(cancellationToken).ConfigureAwait(false);
        var (catalog, offline) = await GetAsync<PluginIndex>(source, item =>
        {
            if (item.SchemaVersion != 1 || item.Plugins is null)
                throw new InvalidDataException("Unsupported plugin index");
            if (item.Plugins.Select(p => p.Id).Distinct().Count() != item.Plugins.Length)
                throw new InvalidDataException("Duplicate plugin ID");
            foreach (var plugin in item.Plugins)
                PluginFiles.Id(plugin.Id);
        }, cancellationToken).ConfigureAwait(false);
        var details = new List<PluginDetails>();
        foreach (var entry in catalog.Plugins)
        {
            var uri = AssetUri(entry.Metadata);
            var (detail, cached) = await GetAsync<PluginDetails>(uri, item => Validate(entry.Id, entry, item), cancellationToken).ConfigureAwait(false);
            details.Add(detail);
            offline |= cached;
        }
        foreach (var id in installedIds ?? Array.Empty<string>())
        {
            if (details.Any(detail => detail.Id == id))
                continue;
            var uri = AssetUri($"plugins/{PluginFiles.Id(id)}.json");
            try
            {
                var (detail, cached) = await GetAsync<PluginDetails>(uri, item => Validate(id, null, item), cancellationToken).ConfigureAwait(false);
                details.Add(detail with { Delisted = true });
                offline |= cached;
            }
            catch (IOException)
            {
                // Historical detail may have disappeared from this Registry entirely.
            }
        }
        return new(details.ToArray(), offline);
    }

    private async Task<Snapshot> ReadDirectAsync(CancellationToken token)
    {
        var snapshotSource = source;
        var offline = false;
        if (source == OfficialIndex)
        {
            var (revision, cachedRevision) = await GetAsync<GitRevision>(OfficialRevision, item =>
            {
                if (item.Sha is not { Length: 40 } || !item.Sha.All(Uri.IsHexDigit))
                    throw new InvalidDataException("Invalid plugin repository commit");
            }, token).ConfigureAwait(false);
            snapshotSource = new Uri(source.AbsoluteUri.Replace("/main/plugins/", $"/{revision.Sha}/plugins/", StringComparison.Ordinal));
            offline = cachedRevision;
        }

        var (catalog, cachedIndex) = await GetAsync<DirectIndex>(snapshotSource, item =>
        {
            if (item.SchemaVersion != 1 || item.Plugins is null ||
                item.Plugins.Select(p => p.Id).Distinct().Count() != item.Plugins.Length)
                throw new InvalidDataException("Invalid direct plugin index");
        }, token).ConfigureAwait(false);
        var details = new List<PluginDetails>();
        var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in catalog.Plugins)
        {
            PluginFiles.Id(entry.Id);
            var path = PluginFiles.Relative(entry.Metadata).Split('/');
            if (path.Length != 2 || path[1] != "info.json" || !directories.Add(path[0]))
                throw new InvalidDataException("Invalid direct plugin metadata path");
            var metadataUri = new Uri(snapshotSource, entry.Metadata);
            var (info, cached) = await GetAsync<DirectPluginInfo>(metadataUri, item =>
            {
                if (item.SchemaVersion != 1 || item.Id != entry.Id || item.Name != entry.Name ||
                    item.Version != entry.Version || item.Description != entry.Description || item.Category != entry.Category ||
                    string.IsNullOrWhiteSpace(item.Author) || item.EntryPoints is not { Length: 1 } ||
                    item.Download?.Kind != "dll" || item.Download.Path != item.EntryPoints[0].Assembly ||
                    PluginFiles.Relative(item.Download.Path).Contains('/') ||
                    !item.Download.Path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                    string.IsNullOrWhiteSpace(item.EntryPoints[0].Type))
                    throw new InvalidDataException("Direct plugin metadata disagrees with index");
                PluginFiles.Relative(item.Icon);
                PluginFiles.Relative(item.Changelog);
                PluginFiles.Relative(item.LicenseFile);
            }, token).ConfigureAwait(false);
            var ep = info.EntryPoints[0];
            var package = new PluginPackage(ep.UiFramework, ep.Platforms, ep.Architectures,
                new Uri(metadataUri, info.Download.Path), info.Download.Sha256, info.Download.Size)
                { DirectInfo = info, DirectoryName = path[0] };
            var changelog = await ReadAssetAsync(new Uri(metadataUri, info.Changelog), token).ConfigureAwait(false);
            var release = new PluginRelease(info.Version, info.ApiVersion, info.MinLauncherVersion, info.MaxLauncherVersion,
                info.Preview, info.Channel, default, false, false, null,
                changelog is null ? info.Changelog : System.Text.Encoding.UTF8.GetString(changelog), [package], info.Dependencies);
            var logo = info.Logo ?? entry.Logo;
            Uri? logoUri = null;
            if (logo is { Kind: "png", Path: { } logoPath } &&
                Path.GetExtension(logoPath).Equals(".png", StringComparison.OrdinalIgnoreCase))
                logoUri = new Uri(metadataUri, PluginFiles.Relative(logoPath));
            var detail = new PluginDetails(1, info.Id, info.Name, info.Author, info.Description, info.Category,
                path[0] + "/" + info.Icon, info.License, false, false, new() { [info.Channel] = info.Version }, [release])
            {
                Localizations = info.Localizations ?? entry.Localizations, Logo = logo, LogoUri = logoUri
            };
            Validate(info.Id, null, detail);
            details.Add(detail);
            offline |= cached;
        }
        return new(details.ToArray(), offline || cachedIndex);
    }

    private static void Validate(string id, PluginSummary? entry, PluginDetails item)
    {
        if (item.SchemaVersion != 1 || item.Id != id ||
            (entry is not null && (item.Name != entry.Name || item.Author != entry.Author || item.Description != entry.Description ||
            item.Category != entry.Category || item.Icon != entry.Icon || item.Deprecated != entry.Deprecated)) ||
            string.IsNullOrWhiteSpace(item.License) || item.Versions is not { Length: > 0 })
            throw new InvalidDataException("Plugin metadata disagrees with index");
        PluginFiles.Relative(item.Icon);
        if (item.Versions.Select(r => r.Version).Distinct().Count() != item.Versions.Length)
            throw new InvalidDataException("Duplicate release");
        foreach (var release in item.Versions)
        {
            _ = new SemVersion(release.Version);
            _ = new SemVersion(release.MinLauncherVersion);
            if (release.MaxLauncherVersion is not null)
                _ = new SemVersion(release.MaxLauncherVersion);
            if (release.Channel is not ("stable" or "beta" or "alpha") ||
                release.Packages is not { Length: > 0 } || release.Dependencies is null)
                throw new InvalidDataException("Invalid release");
            foreach (var dependency in release.Dependencies)
            {
                PluginFiles.Id(dependency.Id);
                _ = new SemVersion(dependency.MinVersion);
                if (dependency.MaxVersion is not null)
                    _ = new SemVersion(dependency.MaxVersion);
            }
            foreach (var package in release.Packages)
            {
                RequireHttps(package.Url);
                if (package.Signature is { } signature)
                    RequireHttps(signature.Url);
                if (package.Size <= 0 || package.Sha256 is not { Length: 64 } ||
                    !package.Sha256.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f') ||
                    package.Platforms is not { Length: > 0 } || package.Architectures is not { Length: > 0 })
                    throw new InvalidDataException("Invalid package");
            }
        }
    }

    internal static void RequireHttps(Uri? uri)
    {
        if (uri is not { IsAbsoluteUri: true, Scheme: "https" } || uri.UserInfo.Length != 0)
            throw new InvalidDataException("Plugin sources require HTTPS");
    }

    private async Task<(T Data, bool Offline)> GetAsync<T>(Uri uri, Action<T> validate, CancellationToken token)
    {
        RequireHttps(uri);
        var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(uri.AbsoluteUri)));
        var file = Path.Combine(cacheDirectory, key + ".json");
        Cached? cache = null;
        T? cachedValue = default;
        T Parse(string body)
        {
            var value = JsonSerializer.Deserialize<T>(body, Json) ?? throw new InvalidDataException("Empty Registry response");
            validate(value);
            return value;
        }
        try
        {
            if (File.Exists(file))
            {
                cache = JsonSerializer.Deserialize<Cached>(await File.ReadAllTextAsync(file, token).ConfigureAwait(false), Json);
                if (cache is not null)
                    cachedValue = Parse(cache.Body);
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or FormatException or ArgumentException)
        {
            cache = null;
        }

        Exception? failure = null;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(12));
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                if (uri == OfficialRevision)
                    request.Headers.UserAgent.ParseAdd("CMCLauncher/" + LauncherUpdates.CurrentVersion);
                if (cache?.ETag is { } tag && System.Net.Http.Headers.EntityTagHeaderValue.TryParse(tag, out var parsed))
                    request.Headers.IfNoneMatch.Add(parsed);
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                RequireHttps(response.RequestMessage?.RequestUri ?? uri);
                if (response.StatusCode == HttpStatusCode.NotModified && cache is not null)
                    return (cachedValue!, false);
                response.EnsureSuccessStatusCode();
                await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                using var buffer = new MemoryStream();
                await PluginFiles.CopyAsync(stream, buffer, 4 * 1024 * 1024, null, timeout.Token).ConfigureAwait(false);
                var body = System.Text.Encoding.UTF8.GetString(buffer.ToArray());
                var data = Parse(body);
                try
                {
                    await PluginFiles.WriteAsync(file, new Cached(response.Headers.ETag?.ToString(), body), token).ConfigureAwait(false);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                return (data, false);
            }
            catch (Exception error) when (!token.IsCancellationRequested &&
                (error is HttpRequestException or OperationCanceledException or IOException or InvalidDataException or JsonException or FormatException or ArgumentException))
            {
                failure = error;
            }
        }
        if (cache is not null)
            return (cachedValue!, true);
        throw new IOException($"Registry unavailable: {uri}", failure);
    }
}
