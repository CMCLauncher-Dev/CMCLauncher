// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// frpc  内网穿透配置管理：管理  frpc  隧道配置项的增删改查。
//
// frpc  tunnel  configuration  management:  manages  adding,  removing, 
// updating,  and  querying  frpc  tunnel  configurations.
// ============================================================================

// ============================================================================
// frpc 配置管理：保存、列出、导入、新建与保存 frpc 的 INI/TOML 配置文件。
// 所有配置都存放在受管根目录下，导入采用暂存目录 + 原子移动，避免损坏。
//
// frpc configuration management: saving, listing, importing, creating, and
// persisting frpc INI/TOML configuration files. All configurations live under
// a managed root directory; imports use a staging directory plus an atomic
// move to avoid corruption.
// ============================================================================

using System.Text;

namespace CMCLauncher;

// 一个已保存的 frpc 配置：相对名称（用于显示）与完整路径。
// A saved frpc configuration: relative name (for display) and full path.
public sealed record FrpcConfiguration(string Name, string Path)
{
    public override string ToString() => Name;
}

// 每次导入使用独立目录；目录导入同时保留 includes、证书等相对引用。
// Each import uses its own directory; directory imports also preserve relative
// references such as includes and certificates.
public sealed class FrpcConfigurations(string root)
{
    // 受管配置根目录（完整路径）。
    // Managed configuration root directory (full path).
    public string Root { get; } = System.IO.Path.GetFullPath(root);

    // 单个配置文件的最大字节数（2 MB）。
    // Maximum byte size of a single configuration file (2 MB).
    const int MaxConfigBytes = 2 * 1024 * 1024;

    // 是否为受支持的配置文件扩展名（.ini / .toml）。
    // Whether the path has a supported configuration file extension (.ini / .toml).
    static bool Supported(string path) =>
        new[] { ".ini", ".toml" }.Contains(
            System.IO.Path.GetExtension(path),
            StringComparer.OrdinalIgnoreCase
        );

    // 递归列出根目录下所有受支持的配置文件（跳过符号链接与 .import- 暂存目录）。
    // Recursively lists all supported configuration files under the root
    // (skipping symbolic links and .import- staging directories).
    public List<FrpcConfiguration> List()
    {
        if (!Directory.Exists(Root))
            return [];
        var result = new List<FrpcConfiguration>();
        void Visit(string directory)
        {
            foreach (var path in Directory.EnumerateFileSystemEntries(directory))
            {
                if (
                    File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)
                    || System.IO.Path.GetFileName(path).StartsWith(".import-")
                )
                    continue;
                if (Directory.Exists(path))
                    Visit(path);
                else if (Supported(path))
                    result.Add(new(System.IO.Path.GetRelativePath(Root, path), path));
            }
        }
        Store.SafePath(Root, ".root-check");
        Visit(Root);
        return result.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    // 校验路径位于受管根目录内且为受支持的配置文件，返回完整路径。
    // Validates that the path is inside the managed root and is a supported
    // configuration file, returning the full path.
    public string Owned(string path)
    {
        var full = Store.SafePath(
            Root,
            System.IO.Path.GetRelativePath(Root, System.IO.Path.GetFullPath(path))
        );
        if (!Supported(full) || !File.Exists(full))
            throw new IOException("Saved INI/TOML configuration not found.");
        return full;
    }

    // 判断路径是否位于受管根目录内。
    // Whether the path is inside the managed root directory.
    public bool Contains(string path) =>
        System
            .IO.Path.GetFullPath(path)
            .StartsWith(
                Root.TrimEnd('\\', '/') + System.IO.Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase
            );

    // 读取配置文件文本（限制 2 MB）。
    // Reads the configuration file text (limited to 2 MB).
    public async Task<string> Read(string path)
    {
        path = Owned(path);
        if (new FileInfo(path).Length > MaxConfigBytes)
            throw new IOException("Configuration is larger than 2 MB.");
        return await File.ReadAllTextAsync(path);
    }

    // 生成不冲突的目录名：重名时追加 " (2)"、" (3)" 等序号。
    // Generates a non-conflicting directory name: appends " (2)", " (3)", etc.
    // when the name already exists.
    string UniqueDirectory(string name)
    {
        if (
            string.IsNullOrWhiteSpace(name)
            || name != System.IO.Path.GetFileName(name)
            || name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0
            || name is "." or ".."
        )
            throw new IOException("Invalid configuration name.");
        name = name.Trim().TrimEnd('.');
        if (name.Length == 0)
            throw new IOException("Invalid configuration name.");
        for (var index = 1; ; index++)
        {
            var path = Store.SafePath(Root, index == 1 ? name : $"{name} ({index})");
            if (!Directory.Exists(path) && !File.Exists(path))
                return path;
        }
    }

    // 导入单个配置文件或整个配置目录：先复制到 .import- 暂存目录，成功后原子移动；
    // 保留 includes、证书等相对引用，限制 64 MB / 2000 文件。
    // Imports a single configuration file or an entire configuration directory:
    // copies into a .import- staging directory first, then moves atomically on
    // success; preserves relative references such as includes and certificates,
    // limited to 64 MB / 2000 files.
    public async Task<List<FrpcConfiguration>> Import(string source, CancellationToken ct)
    {
        source = System.IO.Path.GetFullPath(source);
        var isDirectory = Directory.Exists(source);
        if (!isDirectory && (!Supported(source) || !File.Exists(source)))
            throw new IOException("Choose an INI/TOML file or a configuration folder.");
        if (File.GetAttributes(source).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Configuration links cannot be imported.");
        var sourceRoot = isDirectory ? source : System.IO.Path.GetDirectoryName(source)!;
        if (
            Root.Equals(source, StringComparison.OrdinalIgnoreCase)
            || Root.StartsWith(
                source.TrimEnd('\\', '/') + System.IO.Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase
            )
        )
            throw new IOException("Choose a folder outside the managed configuration directory.");
        var files = new List<string>();
        long bytes = 0;
        void Add(string path)
        {
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Configuration links cannot be imported.");
            if (Directory.Exists(path))
            {
                foreach (var child in Directory.EnumerateFileSystemEntries(path))
                    Add(child);
            }
            else
            {
                ct.ThrowIfCancellationRequested();
                files.Add(path);
                bytes += new FileInfo(path).Length;
                if (files.Count > 2000 || bytes > 64 * 1024 * 1024)
                    throw new IOException("Configuration folder exceeds 64 MB or 2000 files.");
                if (Supported(path) && new FileInfo(path).Length > MaxConfigBytes)
                    throw new IOException("Configuration is larger than 2 MB.");
            }
        }
        Add(source);
        if (!files.Any(Supported))
            throw new IOException("No INI/TOML configurations found.");
        var target = UniqueDirectory(
            isDirectory
                ? new DirectoryInfo(source).Name
                : System.IO.Path.GetFileNameWithoutExtension(source)
        );
        var stage = Store.SafePath(Root, ".import-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();
                var relative = System.IO.Path.GetRelativePath(sourceRoot, file);
                var checkedSource = Store.SafePath(sourceRoot, relative);
                var destination = Store.SafePath(stage, relative);
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(destination)!);
                await using var input = File.OpenRead(checkedSource);
                await using var output = new FileStream(
                    destination,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    81920,
                    true
                );
                await input.CopyToAsync(output, ct);
            }
            ct.ThrowIfCancellationRequested();
            Directory.Move(stage, target);
            return files
                .Where(Supported)
                .Select(p => new FrpcConfiguration(
                    System.IO.Path.GetRelativePath(
                        Root,
                        System.IO.Path.Combine(
                            target,
                            System.IO.Path.GetRelativePath(sourceRoot, p)
                        )
                    ),
                    System.IO.Path.Combine(target, System.IO.Path.GetRelativePath(sourceRoot, p))
                ))
                .ToList();
        }
        finally
        {
            if (Directory.Exists(stage))
                Directory.Delete(stage, true);
        }
    }

    // 新建一个配置：在独立目录下写入 frpc.ini / frpc.toml。
    // Creates a new configuration: writes frpc.ini / frpc.toml into its own
    // directory.
    public async Task<FrpcConfiguration> Create(
        string name,
        string format,
        string text,
        CancellationToken ct
    )
    {
        if (format is not ("ini" or "toml"))
            throw new IOException("Choose INI or TOML.");
        text = EditorLineEndings(text);
        ValidateText(text);
        var directory = UniqueDirectory(name);
        Directory.CreateDirectory(directory);
        var path = Store.SafePath(directory, "frpc." + format);
        try
        {
            ct.ThrowIfCancellationRequested();
            await File.WriteAllTextAsync(path, text, new UTF8Encoding(false), ct);
        }
        catch
        {
            Directory.Delete(directory, true);
            throw;
        }
        return new(System.IO.Path.GetRelativePath(Root, path), path);
    }

    // 校验配置文本非空且不超过 2 MB。
    // Validates that the configuration text is non-empty and at most 2 MB.
    static void ValidateText(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || Encoding.UTF8.GetByteCount(text) > MaxConfigBytes)
            throw new IOException("Enter a configuration between 1 byte and 2 MB.");
    }

    // WinUI TextBox 会返回单独的 CR；落盘时补齐 CRLF，不改动字符串里的字面量 \\r / \\n。
    // WinUI TextBox returns lone CR characters; normalizes to CRLF before
    // writing to disk without touching literal \\r / \\n sequences in the text.
    static string EditorLineEndings(string text) =>
        text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n");

    // 保存配置：先写临时文件再原子替换，避免写一半损坏原文件。
    // Saves the configuration: writes a temporary file first, then replaces the
    // original atomically to avoid corruption from a partial write.
    public async Task Save(string path, string text, CancellationToken ct)
    {
        path = Owned(path);
        text = EditorLineEndings(text);
        ValidateText(text);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temp, text, new UTF8Encoding(false), ct);
            ct.ThrowIfCancellationRequested();
            File.Move(temp, path, true);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }
}