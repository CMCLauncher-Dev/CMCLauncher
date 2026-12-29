// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 插件存储：管理已安装插件记录与本地插件索引。
//
// Plugin  store:  manages  installed  plugin  records  and  the  local  plugin
// index.
// ============================================================================

using System.IO.Compression;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;

namespace CMCLauncher.Plugins;

// 将插件 ID 和校验详情传给两个桌面前端，统一风险提示的最短阅读时间。
// Pass the plugin ID and verification details to both desktop UIs and share the minimum notice duration.
public sealed class PluginIntegrityException(string id, string reason)
    : IOException($"Plugin verification failed ({id}): {reason}")
{
    public const int NoticeSeconds = 5;
    public string PluginId { get; } = id;
    public string Reason { get; } = reason;
}

public record InstalledPlugin(PluginManifest Manifest, string Folder, bool Enabled)
{
    public string? DirectoryName { get; init; }
    public bool Archived { get; init; }
    public string? Error { get; init; }
    public bool RemoveOnRestart { get; init; }
    public InstalledPlugin? Previous { get; init; }
}

public sealed class PluginStore
{
    private const long MaxArchive = 256L * 1024 * 1024;
    private const long MaxExpanded = 512L * 1024 * 1024;
    private readonly HttpClient http;
    private readonly string root;
    private readonly string profileRoot;
    private readonly string legacyRoot;
    private readonly string data;
    private readonly string statePath;
    private readonly SemaphoreSlim gate = new(1);
    private InstalledPlugin[] installed = Array.Empty<InstalledPlugin>();
    private sealed record LocalIndex(int SchemaVersion, InstalledPlugin[] Plugins);

    public PluginStore(string launcherRoot, HttpClient http, PluginEnvironment environment, Uri? registry = null, string? programDirectory = null, Action<string>? diagnostic = null)
    {
        this.http = http;
        Environment = environment;
        profileRoot = Path.Combine(launcherRoot, "plugins");
        // 在读取索引前选定目录，确保缓存、安装、回滚和卸载始终使用同一路径。
        // Resolve the root before reading the index so caching, installation, rollback and removal agree.
        root = ResolveInstallationRoot(programDirectory, profileRoot, environment.Platform);
        legacyRoot = Path.Combine(launcherRoot, "Plugins");
        data = Path.Combine(launcherRoot, "PluginData");
        statePath = Path.Combine(root, "index.json");
        Registry = new(http, Path.Combine(root, "registry-cache"), registry, diagnostic);
        try
        {
            // 优先读取选定目录的索引，再兼容用户目录中的旧记录。
            // Prefer the selected root's index and fall back to older records in the profile.
            var profileIndex = Path.Combine(profileRoot, "index.json");
            var existingState = File.Exists(statePath) ? statePath :
                File.Exists(profileIndex) ? profileIndex : Path.Combine(legacyRoot, "installed.json");
            if (File.Exists(existingState))
            {
                using var index = JsonDocument.Parse(File.ReadAllText(existingState));
                var document = index.RootElement;
                var localIndex = document.ValueKind == JsonValueKind.Array
                    ? new LocalIndex(1, document.Deserialize<InstalledPlugin[]>(PluginRegistry.Json)!)
                    : document.Deserialize<LocalIndex>(PluginRegistry.Json);
                if (localIndex is not { SchemaVersion: 1, Plugins: not null })
                    throw new InvalidDataException("Invalid plugin installation index");
                installed = localIndex.Plugins;
                foreach (var plugin in installed)
                    ValidateRecord(plugin);
                if (installed.Select(p => p.Manifest.Id).Distinct().Count() != installed.Length)
                    throw new InvalidDataException("Duplicate installed plugin");
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or ArgumentException or FormatException or UnauthorizedAccessException)
        {
            ReadError = error.Message;
            installed = Array.Empty<InstalledPlugin>();
        }
    }

    private static string ResolveInstallationRoot(string? programDirectory, string profileRoot, string platform)
    {
        // 系统安装版和 AppImage 使用每用户目录，即使当前进程有权限也不写入共享安装位置。
        // Use per-user storage for Linux packages and AppImages even when running with elevated permissions.
        if (programDirectory is null || (platform == "linux" && DesktopUpdateInstaller.IsPackageManaged(programDirectory)))
            return profileRoot;

        var candidate = Path.Combine(programDirectory, "plugins");
        if (candidate == profileRoot)
            return profileRoot;

        // 用独占创建的临时文件检查实际写权限，关闭时自动删除，不覆盖已有文件。
        // Probe effective permissions with an exclusive, delete-on-close file without replacing existing files.
        try
        {
            Directory.CreateDirectory(candidate);
            using var probe = new FileStream(Path.Combine(candidate, Path.GetRandomFileName()),
                FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            return candidate;
        }
        catch (Exception error) when (error is UnauthorizedAccessException or IOException)
        {
            return profileRoot;
        }
    }

    public string? ReadError { get; }
    public PluginEnvironment Environment { get; }
    // 标识只反映本地 DLL 的内容，不控制插件加载。
    // The badge describes the installed DLL and never gates plugin loading.
    public async Task<bool> IsOfficialAsync(InstalledPlugin plugin)
    {
        if (plugin.Manifest.Author != PluginRegistry.OfficialAuthor) return false;
        try
        {
            var directory = InstallDirectory(plugin);
            var manifest = await ReadManifestAsync(directory, CancellationToken.None).ConfigureAwait(false);
            if (manifest.Id != plugin.Manifest.Id || manifest.Version != plugin.Manifest.Version) return false;
            await using var file = File.OpenRead(Path.Combine(directory, GetEntry(manifest).Assembly));
            using var hash = SHA512.Create();
            return Registry.MatchesOfficial(manifest.Id, manifest.Author, await hash.ComputeHashAsync(file).ConfigureAwait(false));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or JsonException or InvalidOperationException or BadImageFormatException or ArgumentException)
        {
            return false;
        }
    }

    public PluginRegistry Registry { get; }
    public IReadOnlyList<InstalledPlugin> Installed => installed;
    /// <summary>
    /// 新插件的安装根目录。
    /// Root directory for new plugin installations.
    /// </summary>
    public string InstallationRoot => root;
    public bool SafeMode => System.Environment.GetCommandLineArgs().Contains("--disable-plugins", StringComparer.Ordinal)
        || System.Environment.GetEnvironmentVariable("CMCLAUNCHER_DISABLE_PLUGINS") == "1";
    public string DataDirectory(string id) => Path.Combine(data, PluginFiles.Id(id));
    public string InstallDirectory(InstalledPlugin plugin)
    {
        if (plugin.DirectoryName is not { } name)
        {
            var id = PluginFiles.Id(plugin.Manifest.Id);
            var folder = PluginFiles.Id(plugin.Folder);
            var path = Path.Combine(root, id, folder);
            var legacy = Path.Combine(legacyRoot, id, folder);
            return !Directory.Exists(path) && Directory.Exists(legacy) ? legacy : path;
        }
        if (PluginFiles.Relative(name).Contains('/') || name.StartsWith('.') ||
            name.Equals("registry-cache", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("index.json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Invalid plugin installation directory");
        var relative = plugin.Archived ? Path.Combine(".rollback", PluginFiles.Id(plugin.Folder)) : name;
        var destination = Path.Combine(root, relative);
        // 仅已登记的版本及其回滚副本可沿用旧路径，新安装使用选定目录。
        // Only indexed versions and their rollback copies may reuse old paths. New installs use the selected root.
        if (profileRoot != root && !Directory.Exists(destination) &&
            installed.Any(item => item.Folder == plugin.Folder || item.Previous?.Folder == plugin.Folder))
        {
            var old = Path.Combine(profileRoot, relative);
            if (Directory.Exists(old))
                return old;
        }
        return destination;
    }

    private const string ConfigurationFileName = "config.json";

    internal string ConfigurationFilePath(InstalledPlugin plugin)
    {
        var installedVersion = installed.FirstOrDefault(item => item.Manifest.Id == plugin.Manifest.Id);
        var version = installedVersion?.Folder == plugin.Folder ? installedVersion :
            installedVersion?.Previous is { } previous && previous.Folder == plugin.Folder ? previous : plugin;
        return Path.Combine(InstallDirectory(version), ConfigurationFileName);
    }

    internal async Task PrepareConfigurationAsync(InstalledPlugin plugin, CancellationToken token)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await PrepareConfigurationFileAsync(ConfigurationFilePath(plugin), plugin.Previous, token).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    private async Task PrepareConfigurationFileAsync(string path, InstalledPlugin? previous, CancellationToken token)
    {
        var source = previous is null ? null : ConfigurationFilePath(previous);
        if (source is not null && File.Exists(source))
        {
            // 重启前旧版仍可能写入配置，加载新 DLL 前先将最新配置复制到新目录。
            // The previous version may still be used before restart. Copy its latest
            // configuration into the new directory before loading the new DLL.
            var temporary = path + "." + Guid.NewGuid().ToString("N");
            try
            {
                await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete, 81920, useAsync: true))
                await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, 81920, useAsync: true))
                {
                    await input.CopyToAsync(output, token).ConfigureAwait(false);
                    output.Flush(flushToDisk: true);
                }
                token.ThrowIfCancellationRequested();
                File.Move(temporary, path, overwrite: true);
            }
            finally { File.Delete(temporary); }
        }
        else if (!File.Exists(path))
        {
            await PluginFiles.WriteAsync(path, new Dictionary<string, object>(), token).ConfigureAwait(false);
        }
    }

    private void ValidateRecord(InstalledPlugin plugin)
    {
        if (plugin?.Manifest is null || !Guid.TryParseExact(plugin.Folder, "N", out _) ||
            plugin.Manifest.EntryPoints is not { Length: > 0 } ||
            plugin.Manifest.EntryPoints.Any(entry => entry?.Platforms is null || entry.Architectures is null))
            throw new InvalidDataException("Invalid plugin installation record");
        _ = new SemVersion(plugin.Manifest.Version);
        _ = new SemVersion(plugin.Manifest.MinLauncherVersion);
        if (plugin.Manifest.MaxLauncherVersion is { } maximum)
            _ = new SemVersion(maximum);
        _ = InstallDirectory(plugin);
        if (plugin.Previous is { } previous)
        {
            if (previous.Previous is not null || previous.Manifest?.Id != plugin.Manifest.Id)
                throw new InvalidDataException("Invalid plugin rollback record");
            ValidateRecord(previous);
        }
    }

    private async Task SaveAsync(string id, InstalledPlugin? value, CancellationToken token)
    {
        if (ReadError is not null)
            throw new InvalidDataException($"Plugin installation record requires recovery: {ReadError}");
        var next = installed.Where(p => p.Manifest.Id != id).ToList();
        if (value is not null)
            next.Add(value);
        await PluginFiles.WriteAsync(statePath, new LocalIndex(1, next.ToArray()), token).ConfigureAwait(false);
        installed = next.ToArray();
    }

    public async Task InstallAsync(PluginDetails detail, PluginRelease release, IProgress<long>? progress,
        CancellationToken token)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        string? stage = null;
        string? destination = null;
        string? original = null;
        string? backup = null;
        try
        {
            if (ReadError is not null)
                throw new InvalidDataException($"Plugin installation record requires recovery: {ReadError}");
            PluginFiles.Id(detail.Id);
            if (detail.Delisted || !detail.Versions.Contains(release))
                throw new InvalidDataException("Plugin release is unavailable");
            if (Environment.Incompatibility(release) is { } reason)
                throw new InvalidDataException(reason);
            foreach (var dependency in release.Dependencies)
            {
                var version = installed.FirstOrDefault(p => p.Manifest.Id == dependency.Id && p.Enabled && !p.RemoveOnRestart);
                if (dependency.Id == detail.Id || version is null ||
                    new SemVersion(version.Manifest.Version).CompareTo(new(dependency.MinVersion)) < 0 ||
                    (dependency.MaxVersion is { } maximum && new SemVersion(version.Manifest.Version).CompareTo(new(maximum)) > 0))
                    throw new InvalidDataException($"Missing compatible dependency: {dependency.Id}");
            }
            var package = release.Packages.First(p => Environment.Matches(p.UiFramework, p.Platforms, p.Architectures));
            if (package.Size is <= 0 or > MaxArchive)
                throw new InvalidDataException("Invalid plugin download size");
            var folder = Guid.NewGuid().ToString("N");
            stage = Path.Combine(root, ".staging", folder);
            Directory.CreateDirectory(stage);
            var content = Directory.CreateDirectory(Path.Combine(stage, "content")).FullName;
            if (package.DirectInfo is { } info)
            {
                var assembly = PluginFiles.Relative(info.Download.Path);
                if (assembly.Contains('/') || !assembly.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Invalid direct plugin DLL path");
                await DownloadAsync(package, Path.Combine(content, assembly), progress, token).ConfigureAwait(false);
                await PluginFiles.WriteAsync(Path.Combine(content, "info.json"), info, token).ConfigureAwait(false);
            }
            else
            {
                var archive = Path.Combine(stage, "download.zip");
                await DownloadAsync(package, archive, progress, token).ConfigureAwait(false);
                await ExtractAsync(archive, content, token).ConfigureAwait(false);
            }
            var manifest = await ReadManifestAsync(content, token).ConfigureAwait(false);
            if (manifest.Id != detail.Id || manifest.Name != detail.Name || manifest.Author != detail.Author ||
                manifest.License != detail.License || manifest.Version != release.Version || manifest.ApiVersion != release.ApiVersion ||
                manifest.MinLauncherVersion != release.MinLauncherVersion || manifest.MaxLauncherVersion != release.MaxLauncherVersion ||
                manifest.Preview != release.Preview ||
                manifest.Dependencies.Length != release.Dependencies.Length ||
                !manifest.Dependencies.ToHashSet().SetEquals(release.Dependencies))
                throw new InvalidDataException("Plugin manifest disagrees with Registry");
            var entry = GetEntry(manifest);
            if (!entry.Platforms.ToHashSet().SetEquals(package.Platforms) ||
                !entry.Architectures.ToHashSet().SetEquals(package.Architectures))
                throw new InvalidDataException("Plugin package targets disagree with its entry point");
            var old = installed.FirstOrDefault(p => p.Manifest.Id == detail.Id);
            if (old?.Previous is not null || old?.RemoveOnRestart == true)
                throw new InvalidOperationException("Restart to complete the pending operation");
            var next = new InstalledPlugin(manifest, folder, old?.Enabled ?? true)
            {
                Previous = old,
                DirectoryName = package.DirectInfo is null ? null :
                    package.DirectoryName ?? throw new InvalidDataException("Missing direct plugin directory")
            };
            await PrepareConfigurationFileAsync(Path.Combine(content, ConfigurationFileName), old, token).ConfigureAwait(false);
            var target = InstallDirectory(next);
            if (next.DirectoryName is not null && old?.DirectoryName is not null)
            {
                var archived = old with { Archived = true };
                var oldPath = InstallDirectory(old);
                var archivePath = InstallDirectory(archived);
                Directory.CreateDirectory(Path.GetDirectoryName(archivePath)!);
                Directory.Move(oldPath, archivePath);
                original = oldPath;
                backup = archivePath;
                next = next with { Previous = archived };
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            Directory.Move(content, target);
            destination = target;
            await SaveAsync(detail.Id, next, token).ConfigureAwait(false);
            destination = null;
            backup = null;
        }
        finally
        {
            try
            {
                TryDelete(destination);
                if (backup is not null)
                    Directory.Move(backup, original!);
                // 成功、取消和校验失败均清理本次安装的暂存目录。
                // Clean up this staging directory after success, cancellation or verification failure.
                TryDelete(stage);
            }
            finally { gate.Release(); }
        }
    }

    // 在独占打开的暂存文件上校验下载内容，完成后才允许写入安装清单。
    // Verify the downloaded bytes while holding the staging file exclusively, before writing the installation manifest.
    private async Task DownloadAsync(PluginPackage package, string path, IProgress<long>? progress, CancellationToken token)
    {
        PluginRegistry.RequireHttps(package.Url);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        using var response = await http.GetAsync(package.Url, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        PluginRegistry.RequireHttps(response.RequestMessage?.RequestUri ?? package.Url);
        response.EnsureSuccessStatusCode();
        await using var input = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, useAsync: true);
        var info = package.DirectInfo;
        long size;
        try
        {
            size = await PluginFiles.CopyAsync(input, output, package.Size, progress, timeout.Token).ConfigureAwait(false);
        }
        catch (InvalidDataException) when (info is not null)
        {
            throw new PluginIntegrityException(info.Id, $"DLL > {package.Size} bytes");
        }
        output.Position = 0;
        using var sha256 = SHA256.Create();
        var hash = await sha256.ComputeHashAsync(output, timeout.Token).ConfigureAwait(false);
        // 分别比对包记录和 info.json，防止其中一份元数据与实际 DLL 不一致。
        // Compare the DLL with both the package record and info.json to detect disagreement with either source.
        var actual = Convert.ToHexString(hash);
        if (info is not null)
        {
            if (!actual.Equals(info.Download.Sha256, StringComparison.OrdinalIgnoreCase) ||
                !actual.Equals(package.Sha256, StringComparison.OrdinalIgnoreCase) ||
                size != info.Download.Size || size != package.Size)
                throw new PluginIntegrityException(info.Id,
                    $"info.json · SHA-256 ({info.Download.Size} B)\n{info.Download.Sha256}\n\nDLL · SHA-256 ({size} B)\n{actual}");
            // 重新从文件开头计算官方清单要求的 SHA-512。
            // Rewind the stream before computing the additional SHA-512 digest for the official catalog.
            if (package.OfficialSha512 is { } expected)
            {
                output.Position = 0;
                using var sha512 = SHA512.Create();
                var digest = await sha512.ComputeHashAsync(output, timeout.Token).ConfigureAwait(false);
                if (!Convert.ToHexString(digest).Equals(expected, StringComparison.OrdinalIgnoreCase))
                    throw new PluginIntegrityException(info.Id, "SHA-512");
            }
            return;
        }
        if (size != package.Size || !actual.Equals(package.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Plugin size or SHA256 mismatch");
    }

    internal static async Task ExtractAsync(string archive, string directory, CancellationToken token)
    {
        await new BackgroundWork(token);
        using var zip = ZipFile.OpenRead(archive);
        if (zip.Entries.Count > 4096)
            throw new InvalidDataException("Too many plugin archive entries");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var remaining = MaxExpanded;
        foreach (var entry in zip.Entries)
        {
            token.ThrowIfCancellationRequested();
            var folder = entry.FullName.EndsWith('/');
            var path = PluginFiles.Relative(folder ? entry.FullName[..^1] : entry.FullName);
            if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Plugin archive contains an executable");
            var unixType = (entry.ExternalAttributes >> 16) & 0xf000;
            if (!seen.Add(path) || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0 ||
                (unixType != 0 && unixType != (folder ? 0x4000 : 0x8000)) || entry.Length > remaining)
                throw new InvalidDataException("Unsafe plugin archive entry");
            var target = Path.Combine(directory, path);
            if (folder)
            {
                Directory.CreateDirectory(target);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await using var source = entry.Open();
            await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            remaining -= await PluginFiles.CopyAsync(source, output, entry.Length, null, token).ConfigureAwait(false);
        }
    }

    public async Task<PluginManifest> ReadManifestAsync(string directory, CancellationToken token)
    {
        var infoPath = Path.Combine(directory, "info.json");
        var direct = File.Exists(infoPath);
        await using var stream = File.OpenRead(direct ? infoPath : Path.Combine(directory, "plugin.json"));
        if (stream.Length > 1024 * 1024)
            throw new InvalidDataException("Plugin manifest exceeds size limit");
        var manifest = (direct
            ? await JsonSerializer.DeserializeAsync<DirectPluginInfo>(stream, PluginRegistry.Json, token).ConfigureAwait(false)
            : await JsonSerializer.DeserializeAsync<PluginManifest>(stream, PluginRegistry.Json, token).ConfigureAwait(false))
            ?? throw new InvalidDataException("Empty plugin manifest");
        if (manifest.SchemaVersion != 1 || (!direct && manifest.Preview) || manifest.Dependencies is null || manifest.EntryPoints is null ||
            !Environment.Supports(manifest.ApiVersion, manifest.MinLauncherVersion, manifest.MaxLauncherVersion))
            throw new InvalidDataException("Unsupported plugin manifest");
        PluginFiles.Id(manifest.Id);
        _ = new SemVersion(manifest.Version);
        var icon = PluginFiles.Relative(manifest.Icon);
        if (!direct && !File.Exists(Path.Combine(directory, icon)))
            throw new InvalidDataException("Plugin icon is missing");
        var entry = GetEntry(manifest);
        var assembly = PluginFiles.Relative(entry.Assembly);
        if (assembly.Contains('/') || !assembly.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(Path.Combine(directory, assembly)) || string.IsNullOrWhiteSpace(entry.Type))
            throw new InvalidDataException("Invalid plugin entry assembly");
        var assemblyPath = Path.Combine(directory, assembly);
        if (manifest is DirectPluginInfo info)
        {
            await using var dll = File.OpenRead(assemblyPath);
            using var sha256 = SHA256.Create();
            if (info.Download.Kind != "dll" || info.Download.Path != assembly || dll.Length != info.Download.Size ||
                !Convert.ToHexString(await sha256.ComputeHashAsync(dll, token).ConfigureAwait(false))
                    .Equals(info.Download.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Direct plugin size or SHA256 mismatch");
        }
        ValidateEntryAssembly(assemblyPath, entry.Type);
        ValidateProjectDependencies(directory, assemblyPath);
        return manifest;
    }

    private static void ValidateProjectDependencies(string directory, string assemblyPath)
    {
        var depsPath = Path.ChangeExtension(assemblyPath, ".deps.json");
        if (!File.Exists(depsPath))
            return;
        using var file = File.OpenRead(depsPath);
        if (file.Length > 4 * 1024 * 1024)
            throw new InvalidDataException("Plugin dependency manifest exceeds size limit");
        using var document = JsonDocument.Parse(file);
        var root = document.RootElement;
        var targetName = root.GetProperty("runtimeTarget").GetProperty("name").GetString()
            ?? throw new InvalidDataException("Missing plugin runtime target");
        var target = root.GetProperty("targets").GetProperty(targetName);
        foreach (var library in root.GetProperty("libraries").EnumerateObject())
        {
            if (library.Value.GetProperty("type").GetString() != "project" ||
                !target.TryGetProperty(library.Name, out var assets) ||
                !assets.TryGetProperty("runtime", out var files))
                continue;
            foreach (var runtime in files.EnumerateObject())
            {
                var name = Path.GetFileName(PluginFiles.Relative(runtime.Name));
                if (name.Equals("CMCLauncher.Plugin.Abstractions.dll", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!File.Exists(Path.Combine(directory, name)) &&
                    !File.Exists(Path.Combine(directory, "dependencies", name)))
                    throw new InvalidDataException($"Missing plugin dependency assembly: {name}");
            }
        }
    }

    private static void ValidateEntryAssembly(string path, string entryType)
    {
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        if (!pe.HasMetadata || pe.PEHeaders.CorHeader is not { EntryPointTokenOrRelativeVirtualAddress: 0 } header ||
            !header.Flags.HasFlag(CorFlags.ILOnly) || header.Flags.HasFlag(CorFlags.Requires32Bit))
            throw new InvalidDataException("Plugin entry must be a managed class library");
        var metadata = pe.GetMetadataReader();
        if (!metadata.IsAssembly || !metadata.TypeDefinitions.Any(handle =>
        {
            var type = metadata.GetTypeDefinition(handle);
            return (type.Attributes & TypeAttributes.VisibilityMask) == TypeAttributes.Public &&
                (type.Attributes & (TypeAttributes.Abstract | TypeAttributes.Interface)) == 0 &&
                $"{metadata.GetString(type.Namespace)}.{metadata.GetString(type.Name)}" == entryType;
        }))
            throw new InvalidDataException("Plugin entry type is missing or is not a public class");
        foreach (var handle in metadata.AssemblyReferences)
        {
            var reference = metadata.GetAssemblyReference(handle);
            if (metadata.StringComparer.Equals(reference.Name, "System.Runtime") &&
                reference.Version.Major > System.Environment.Version.Major)
                throw new InvalidDataException("Plugin requires a newer .NET runtime");
        }
    }

    public PluginEntry GetEntry(PluginManifest manifest) =>
        manifest.EntryPoints.SingleOrDefault(e => Environment.Matches(e.UiFramework, e.Platforms, e.Architectures))
        ?? throw new InvalidDataException("No compatible plugin entry point");

    public async Task ChangeAsync(string id, Func<InstalledPlugin, InstalledPlugin?> change, CancellationToken token = default)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var current = installed.Single(p => p.Manifest.Id == id);
            var replacement = change(current);
            if (replacement is null && current.DirectoryName is not null &&
                Directory.Exists(InstallDirectory(current)))
            {
                var activeFolder = InstallDirectory(current);
                var removedFolder = InstallDirectory(current with { Archived = true });
                Directory.CreateDirectory(Path.GetDirectoryName(removedFolder)!);
                token.ThrowIfCancellationRequested();
                Directory.Move(activeFolder, removedFolder);
                try
                {
                    await SaveAsync(id, null, token).ConfigureAwait(false);
                }
                catch
                {
                    Directory.Move(removedFolder, activeFolder);
                    throw;
                }
                TryDelete(removedFolder);
                return;
            }
            if (replacement is not { Archived: true })
            {
                await SaveAsync(id, replacement, token).ConfigureAwait(false);
                return;
            }

            var active = replacement with { Archived = false };
            var candidate = InstallDirectory(current);
            var candidateBackup = InstallDirectory(current with { Archived = true });
            var previousBackup = InstallDirectory(replacement);
            var previous = InstallDirectory(active);
            Directory.Move(candidate, candidateBackup);
            var restored = false;
            try
            {
                Directory.Move(previousBackup, previous);
                restored = true;
                await SaveAsync(id, active, token).ConfigureAwait(false);
            }
            catch
            {
                if (restored)
                    Directory.Move(previous, previousBackup);
                Directory.Move(candidateBackup, candidate);
                throw;
            }
            TryDelete(candidateBackup);
        }
        finally { gate.Release(); }
    }

    internal static void TryDelete(string? directory)
    {
        if (directory is null || !Directory.Exists(directory))
            return;
        try { Directory.Delete(directory, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}