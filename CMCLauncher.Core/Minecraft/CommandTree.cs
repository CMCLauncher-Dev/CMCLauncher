// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// Minecraft 命令树：解析 mcmeta 命令报告（commands/data.json），构建命令
// 分支树，支持命令分类、路径查找、可执行性判断与命令预览生成。
//
// Minecraft command tree: parses the mcmeta command report
// (commands/data.json), builds a command branch tree, and supports command
// categorization, path lookup, executability checks, and command preview
// generation.
// ============================================================================

using System.Text.Json;
using System.Text.RegularExpressions;

namespace CMCLauncher;

/// <summary>
/// Minecraft 命令树：解析 mcmeta 命令报告，构建命令分支树，
/// 支持命令分类、路径查找、可执行性判断与命令预览生成。
/// </summary>
/// <summary>
/// Minecraft command tree: parses the mcmeta command report, builds a command
/// branch tree, and supports command categorization, path lookup,
/// executability checks, and command preview generation.
/// </summary>
public sealed class CommandTree
{
    /// <summary>
    /// 命令分支：名称、是否为参数、解析器类型、注册表、单目标与仅玩家标记。
    /// </summary>
    /// <summary>
    /// Command branch: name, whether it is an argument, parser type, registry,
    /// single-target, and players-only flags.
    /// </summary>
    public sealed record Branch(string Name, bool Argument, string Parser, string? Registry = null, bool SingleTarget = false, bool PlayersOnly = false);

    /// <summary>
    /// 命令分类列表（用于 UI 筛选）。
    /// </summary>
    /// <summary>
    /// Command category list (for UI filtering).
    /// </summary>
    public static IReadOnlyList<string> Categories { get; } = Array.AsReadOnly(new[]
    {
        "All commands", "Common commands", "Server administration", "World and blocks",
        "Entities and players", "Other commands",
    });

    /// <summary>
    /// 根据命令名称返回其分类索引（0=全部，1=常用，2=服务器管理，3=世界与方块，4=实体与玩家，5=其他）。
    /// </summary>
    /// <summary>
    /// Returns the category index for a command name
    /// (0=all, 1=common, 2=server admin, 3=world and blocks, 4=entities and players, 5=other).
    /// </summary>
    /// <param name="command">命令名称（如 "minecraft:give"）。/ Command name (e.g. "minecraft:give").</param>
    /// <returns>分类索引。/ Category index.</returns>
    public static int CategoryOf(string command) =>
        command[(command.LastIndexOf(':') + 1)..] switch
        {
            "give" or "tp" or "teleport" or "gamemode" or "effect" or "help" => 1,
            "op" or "deop" or "kick" or "ban" or "ban-ip" or "banlist" or "pardon"
                or "pardon-ip" or "whitelist" or "list" or "save-all" or "save-on"
                or "save-off" or "stop" or "setidletimeout" or "reload" or "transfer" => 2,
            "fill" or "fillbiome" or "setblock" or "clone" or "time" or "weather"
                or "gamerule" or "difficulty" or "worldborder" or "locate" or "forceload"
                or "setworldspawn" or "place" => 3,
            "summon" or "kill" or "attribute" or "damage" or "ride" or "spectate"
                or "clear" or "enchant" or "item" or "experience" or "xp" or "spawnpoint"
                or "tag" or "team" or "advancement" => 4,
            _ => 5,
        };

    /// <summary>
    /// 判断命令是否匹配当前筛选条件（分类 + 搜索关键词）。
    /// </summary>
    /// <summary>
    /// Determines whether a command matches the current filter
    /// (category + search keyword).
    /// </summary>
    /// <param name="name">命令名称。/ Command name.</param>
    /// <param name="label">命令显示标签。/ Command display label.</param>
    /// <param name="category">分类索引（0 表示全部）。/ Category index (0 means all).</param>
    /// <param name="query">搜索关键词（可为 null）。/ Search keyword (nullable).</param>
    /// <returns>是否匹配。/ Whether it matches.</returns>
    public static bool MatchesCommand(string name, string label, int category, string? query)
    {
        if (category > 0 && CategoryOf(name) != category)
            return false;
        var search = query?.Trim().TrimStart('/') ?? "";
        return search.Length == 0
            || name.Contains(search, StringComparison.OrdinalIgnoreCase)
            || label.Contains(search, StringComparison.OrdinalIgnoreCase);
    }

    // 命令树节点：分支信息、可执行标记、重定向路径与子节点字典。
    // Command tree node: branch info, executable flag, redirect path, and
    // children dictionary.
    sealed record Node(
        Branch Branch,
        bool Executable,
        string[]? Redirect,
        Dictionary<string, Node> Children
    );

    readonly Node root;

    CommandTree(Node root) => this.root = root;

    /// <summary>
    /// 从本地文件加载命令树（限制 32MB，最大深度 128）。
    /// </summary>
    /// <summary>
    /// Loads a command tree from a local file (32 MB limit, max depth 128).
    /// </summary>
    /// <param name="path">命令报告 JSON 文件路径。/ Path to the command report JSON file.</param>
    /// <returns>构建好的 CommandTree。/ The constructed CommandTree.</returns>
    public static CommandTree Load(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > 32 * 1024 * 1024)
            throw new IOException("The command report exceeds 32 MB.");
        using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 128 });
        return new CommandTree(Read(document.RootElement, "", true));
    }

    /// <summary>
    /// 加载原版命令树：优先使用本地缓存，未命中时从 mcmeta GitHub 仓库下载。
    /// 版本 ID 经过严格校验（仅允许小写字母数字及 ._-，禁止路径穿越）。
    /// </summary>
    /// <summary>
    /// Loads a vanilla command tree: prefers the local cache; on a miss,
    /// downloads from the mcmeta GitHub repository. The version ID is strictly
    /// validated (lowercase alphanumerics and ._- only; path traversal
    /// forbidden).
    /// </summary>
    /// <param name="http">HTTP 客户端。/ HTTP client.</param>
    /// <param name="cacheDirectory">缓存目录。/ Cache directory.</param>
    /// <param name="version">Minecraft 版本 ID。/ Minecraft version ID.</param>
    /// <param name="ct">取消令牌。/ Cancellation token.</param>
    /// <returns>命令树；版本无效或服务器返回 404 时返回 null。/ Command tree; null if the version is invalid or the server returns 404.</returns>
    public static async Task<CommandTree?> LoadVanilla(
        HttpClient http,
        string cacheDirectory,
        string version,
        CancellationToken ct
    )
    {
        version = version.Trim().ToLowerInvariant();
        // 版本 ID 校验：防止路径穿越与非法字符。
        // Version ID validation: prevents path traversal and illegal characters.
        if (
            !Regex.IsMatch(version, @"^[a-z0-9][a-z0-9._-]{0,63}$")
            || version.Contains("..", StringComparison.Ordinal)
            || version.EndsWith('.')
        )
            return null;
        var path = Store.SafePath(cacheDirectory, version + "-commands.json");
        // 优先使用本地缓存；缓存损坏时回退到网络下载。
        // Prefers the local cache; falls back to network download if the cache
        // is corrupted.
        if (File.Exists(path))
        {
            try
            {
                return Load(path);
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException)
            { }
        }
        using var response = await http.GetAsync(
            $"https://raw.githubusercontent.com/misode/mcmeta/{version}-summary/commands/data.json",
            HttpCompletionOption.ResponseHeadersRead,
            ct
        );
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();
        Directory.CreateDirectory(cacheDirectory);
        // 下载过程使用临时文件 + 原子移动，避免写入不完整文件。
        // The download uses a temp file + atomic move to avoid writing
        // incomplete files.
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var source = await response.Content.ReadAsStreamAsync(ct))
            await using (var output = File.Open(temp, FileMode.CreateNew, FileAccess.Write))
            {
                var buffer = new byte[32768];
                int read;
                while ((read = await source.ReadAsync(buffer, ct)) != 0)
                {
                    if (output.Length + read > 32L * 1024 * 1024)
                        throw new IOException("The command report exceeds 32 MB.");
                    await output.WriteAsync(buffer.AsMemory(0, read), ct);
                }
            }
            var tree = Load(temp);
            ct.ThrowIfCancellationRequested();
            File.Move(temp, path, true);
            return tree;
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }

    // 递归解析命令报告 JSON 元素，构建命令树节点。
    // 校验类型（root/literal/argument）、解析器、可执行标记、重定向与子节点。
    // Recursively parses a command report JSON element, building a command
    // tree node. Validates type (root/literal/argument), parser, executable
    // flag, redirect, and children.
    static Node Read(
        JsonElement element,
        string name,
        bool root = false,
        bool nestedCommand = false
    )
    {
        if (
            element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty("type", out var type)
            || type.ValueKind != JsonValueKind.String
            || (
                root
                    ? type.GetString() != "root"
                    : type.GetString() is not ("literal" or "argument")
            )
            || name.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))
        )
            throw new InvalidDataException("Invalid Minecraft command report.");
        var argument = type.GetString() == "argument";
        var parser =
            element.TryGetProperty("parser", out var parserNode)
            && parserNode.ValueKind == JsonValueKind.String
                ? parserNode.GetString()!
                : "";
        var executable =
            element.TryGetProperty("executable", out var flag)
            && flag.ValueKind == JsonValueKind.True;
        var redirect =
            element.TryGetProperty("redirect", out var target)
            && target.ValueKind == JsonValueKind.Array
                ? target
                    .EnumerateArray()
                    .Select(part =>
                        part.ValueKind == JsonValueKind.String
                            ? part.GetString()!
                            : throw new InvalidDataException("Invalid command redirect.")
                    )
                    .ToArray()
            : nestedCommand
            && name == "run"
            && !argument
            && !executable
            && !element.TryGetProperty("children", out _)
                ? []
            : null;
        var children = new Dictionary<string, Node>(StringComparer.Ordinal);
        if (
            element.TryGetProperty("children", out var entries)
            && entries.ValueKind == JsonValueKind.Object
        )
            foreach (var property in entries.EnumerateObject())
                if (
                    !children.TryAdd(
                        property.Name,
                        Read(
                            property.Value,
                            property.Name,
                            nestedCommand: nestedCommand
                                || (
                                    root
                                    && name.Length == 0
                                    && property.Name is "execute" or "return"
                                )
                        )
                    )
                )
                    throw new InvalidDataException("Duplicate command branch.");
        var registry = element.TryGetProperty("properties", out var properties)
            && properties.ValueKind == JsonValueKind.Object
            && properties.TryGetProperty("registry", out var registryNode)
            && registryNode.ValueKind == JsonValueKind.String
            ? registryNode.GetString()
            : null;
        bool HasProperty(string property, string value) =>
            properties.ValueKind == JsonValueKind.Object
            && properties.TryGetProperty(property, out var entry)
            && entry.ValueKind == JsonValueKind.String
            && entry.GetString() == value;
        return new(
            new(name, argument, parser, registry, HasProperty("amount", "single"), HasProperty("type", "players")),
            executable, redirect, children
        );
    }

    // 沿重定向链追踪到最终节点（使用引用相等性防止循环）。
    // Follows the redirect chain to the final node (uses reference equality
    // to prevent cycles).
    Node Follow(Node node)
    {
        var seen = new HashSet<Node>(ReferenceEqualityComparer.Instance);
        while (node.Redirect is { } redirect && seen.Add(node))
        {
            var redirected = root;
            foreach (var step in redirect)
                if (!redirected.Children.TryGetValue(step, out redirected!))
                    return node;
            node = redirected;
        }
        return node;
    }

    // 按路径查找命令树节点，路径中任一步骤不存在时抛出异常。
    // Finds a command tree node by path; throws if any step in the path
    // does not exist.
    Node Find(IEnumerable<string> path)
    {
        var node = root;
        foreach (var part in path)
            node = Follow(node).Children.TryGetValue(part, out var child)
                ? child
                : throw new ArgumentException("Invalid command branch.");
        return node;
    }

    /// <summary>
    /// 获取指定路径下的所有可选分支（用于 UI 自动补全）。
    /// </summary>
    /// <summary>
    /// Gets all available branches at the specified path (for UI
    /// auto-completion).
    /// </summary>
    /// <param name="path">命令路径。/ Command path.</param>
    /// <returns>可选分支列表。/ List of available branches.</returns>
    public IReadOnlyList<Branch> Choices(IEnumerable<string> path) =>
        Follow(Find(path)).Children.Values.Select(node => node.Branch).ToArray();

    /// <summary>
    /// 判断指定路径是否可执行（自身或重定向目标可执行）。
    /// </summary>
    /// <summary>
    /// Determines whether the specified path is executable (either itself or
    /// its redirect target).
    /// </summary>
    /// <param name="path">命令路径。/ Command path.</param>
    /// <returns>是否可执行。/ Whether it is executable.</returns>
    public bool IsExecutable(IEnumerable<string> path)
    {
        var node = Find(path);
        return node.Executable || Follow(node).Executable;
    }

    /// <summary>
    /// 生成命令预览字符串：将路径与参数拼接为完整的命令文本。
    /// 校验布尔值与坐标参数的合法性，非法时返回空字符串。
    /// </summary>
    /// <summary>
    /// Generates a command preview string: joins the path and arguments into
    /// a complete command text. Validates boolean and coordinate argument
    /// legality; returns an empty string when invalid.
    /// </summary>
    /// <param name="path">命令路径。/ Command path.</param>
    /// <param name="arguments">参数值列表（与路径等长）。/ Argument values list (same length as path).</param>
    /// <returns>命令预览字符串（以 / 开头）；不可执行或参数非法时返回空字符串。/ Command preview string (starts with /); empty string if not executable or arguments are invalid.</returns>
    public string Preview(IReadOnlyList<string> path, IReadOnlyList<string> arguments)
    {
        if (path.Count == 0 || path.Count != arguments.Count)
            return "";
        var node = root;
        var tokens = new List<string>();
        for (var index = 0; index < path.Count; index++)
        {
            node = Follow(node).Children[path[index]];
            var value = node.Branch.Argument ? arguments[index].Trim() : node.Branch.Name;
            if (value.Length == 0 || value.Any(char.IsControl))
                return "";
            if (node.Branch.Parser == "brigadier:bool" && value is not ("true" or "false"))
                return "";
            if (node.Branch.Parser is ("minecraft:block_pos" or "minecraft:vec3" or "minecraft:column_pos" or "minecraft:vec2")
                && !CommandGenerator.ValidTreeCoordinates(node.Branch.Parser, value))
                return "";
            tokens.Add(value);
        }
        return (node.Executable || Follow(node).Executable) ? "/" + string.Join(" ", tokens) : "";
    }
}
