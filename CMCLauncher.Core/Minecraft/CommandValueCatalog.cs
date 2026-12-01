// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 命令值目录：为命令生成器提供参数值选项（NBT 键、解析器选项、目标选择器、
// 注册表映射）、本地化语言文件加载，以及注册表数据（物品/方块/实体等）的
// 在线加载与本地化显示。
//
// Command value catalog: provides argument value options (NBT keys, parser
// options, target selectors, registry mappings), localized language file
// loading, and online loading + localized display of registry data (items,
// blocks, entities, etc.) for the command generator.
// ============================================================================

namespace CMCLauncher;

/// <summary>
/// 命令值目录：为命令生成器提供参数值选项、本地化语言文件加载，
/// 以及注册表数据的在线加载与本地化显示。
/// </summary>
/// <summary>
/// Command value catalog: provides argument value options, localized language
/// file loading, and online loading + localized display of registry data for
/// the command generator.
/// </summary>
public static class CommandValueCatalog
{
    // 常用 NBT 键列表（用于 NBT 值自动补全）。
    // Common NBT keys list (for NBT value auto-completion).
    static readonly string[] NbtKeys =
    [
        "Age", "ArmorItems", "Attributes", "BlockEntityTag", "CanDestroy", "CanPlaceOn",
        "Count", "CustomModelData", "CustomName", "Damage", "Enchantments", "StoredEnchantments", "ench", "Glowing",
        "HandItems", "Health", "HideFlags", "Invisible", "Invulnerable", "Item", "Items",
        "Lore", "Motion", "Name", "NoAI", "NoGravity", "Passengers", "Pos", "Rotation",
        "Silent", "Tags", "Unbreakable", "UUID", "display", "id", "tag", "lvl", "Slot",
        "amount", "count", "duration", "amplifier", "levels", "modifiers", "operation",
        "slot", "type", "text", "color", "italic", "bold", "show_in_tooltip", "components"
    ];

    /// <summary>
    /// 获取 NBT 值的可选选项：根据 NBT 类型与键名返回默认值列表，
    /// 当前值合法时置于列表首位。
    /// </summary>
    /// <summary>
    /// Gets the available options for an NBT value: returns a default value
    /// list based on the NBT type and key name; the current value is placed
    /// first when valid.
    /// </summary>
    /// <param name="type">NBT 值类型。/ NBT value type.</param>
    /// <param name="key">NBT 键名。/ NBT key name.</param>
    /// <param name="current">当前值。/ Current value.</param>
    /// <returns>可选值列表。/ List of available values.</returns>
    public static IReadOnlyList<string> NbtValueOptions(ItemTagType type, string key, string current)
    {
        IEnumerable<string> defaults = type switch
        {
            ItemTagType.String when key is "color" or "Color" =>
                new[] { "" }.Concat(OptionsForArgument("minecraft:color").Where(color => color != "reset")),
            ItemTagType.String when key is "operation" => ["", "add_value", "add_multiplied_base", "add_multiplied_total"],
            ItemTagType.String when key is "slot" or "Slot" => ["", "any", "mainhand", "offhand", "head", "chest", "legs", "feet"],
            ItemTagType.String => [""],
            ItemTagType.Byte => ["0", "1", "-1"],
            ItemTagType.Short or ItemTagType.Int or ItemTagType.Long => ["0", "1", "2", "10", "-1"],
            ItemTagType.Float or ItemTagType.Double => ["0", "0.5", "1", "2", "-1"],
            _ => [],
        };
        return (CommandGenerator.IsValidNbtValue(type, current) ? defaults.Prepend(current) : defaults)
            .Distinct(StringComparer.Ordinal).ToArray();
    }

    /// <summary>
    /// 获取表单字段的可选选项（如白名单操作、列表类型、保存选项）。
    /// </summary>
    /// <summary>
    /// Gets the available options for a form field (e.g. whitelist action,
    /// list type, save option).
    /// </summary>
    /// <param name="field">字段名称。/ Field name.</param>
    /// <returns>可选值列表。/ List of available values.</returns>
    public static IReadOnlyList<string> OptionsForField(string field) => field switch
    {
        "Whitelist action" => ["on", "off", "list", "reload", "add", "remove"],
        "List type (optional)" => ["players", "ips"],
        "Save option (optional)" => ["flush"],
        _ => [],
    };

    /// <summary>
    /// 根据 Brigadier 解析器类型返回可选值列表
    /// （如 gamemode、color、item_slot、dimension 等）。
    /// </summary>
    /// <summary>
    /// Returns the available value list for a Brigadier parser type
    /// (e.g. gamemode, color, item_slot, dimension, etc.).
    /// </summary>
    /// <param name="parser">解析器标识（如 "minecraft:gamemode"）。/ Parser identifier (e.g. "minecraft:gamemode").</param>
    /// <returns>可选值列表。/ List of available values.</returns>
    public static IReadOnlyList<string> OptionsForArgument(string parser) =>
        parser switch
        {
            "brigadier:bool" => ["true", "false"],
            "minecraft:gamemode" => ["survival", "creative", "adventure", "spectator"],
            "minecraft:entity_anchor" => ["feet", "eyes"],
            "minecraft:template_mirror" => ["none", "left_right", "front_back"],
            "minecraft:template_rotation" =>
                ["none", "clockwise_90", "clockwise_180", "counterclockwise_90"],
            "minecraft:heightmap" => ["world_surface", "ocean_floor", "motion_blocking", "motion_blocking_no_leaves"],
            "minecraft:operation" => ["=", "+=", "-=", "*=", "/=", "%=", "<", ">", "><"],
            "minecraft:swizzle" => ["x", "y", "z", "xy", "xz", "yz", "xyz"],
            "minecraft:color" =>
            [
                "black", "dark_blue", "dark_green", "dark_aqua", "dark_red", "dark_purple",
                "gold", "gray", "dark_gray", "blue", "green", "aqua", "red", "light_purple",
                "yellow", "white", "reset",
            ],
            "minecraft:scoreboard_slot" => new[] { "list", "sidebar", "below_name" }
                .Concat(OptionsForArgument("minecraft:color")
                    .Where(color => color != "reset").Select(color => "sidebar.team." + color))
                .ToArray(),
            "minecraft:item_slot" => ItemSlots(false),
            "minecraft:item_slots" => ItemSlots(true),
            "minecraft:dimension" => ["minecraft:overworld", "minecraft:the_nether", "minecraft:the_end"],
            _ => [],
        };

    // 生成物品槽位列表：命名槽位 + 索引槽位（container/hotbar 等），
    // allowGroups 为 true 时额外包含通配符组（如 armor.*）。
    // Generates the item slot list: named slots + indexed slots
    // (container/hotbar, etc.); when allowGroups is true, also includes
    // wildcard groups (e.g. armor.*).
    static IReadOnlyList<string> ItemSlots(bool allowGroups)
    {
        string[] named = ["weapon.mainhand", "weapon.offhand", "armor.head", "armor.chest", "armor.legs", "armor.feet", "horse.saddle"];
        (string Name, int Count)[] indexed =
        [
            ("container", 54), ("hotbar", 9), ("inventory", 27), ("enderchest", 27),
            ("villager", 8), ("horse", 15),
        ];
        var slots = named.Concat(indexed.SelectMany(group =>
            Enumerable.Range(0, group.Count).Select(index => $"{group.Name}.{index}")
        ));
        return (allowGroups
            ? slots.Concat(indexed.Select(group => group.Name + ".*")).Concat(["armor.*", "weapon.*"])
            : slots).ToArray();
    }

    /// <summary>
    /// 获取目标选择器列表（@p/@r/@s/@a/@e/@n）：
    /// 根据解析器类型、单目标与仅玩家约束过滤。
    /// </summary>
    /// <summary>
    /// Gets the target selector list (@p/@r/@s/@a/@e/@n):
    /// filtered by parser type, single-target, and players-only constraints.
    /// </summary>
    /// <param name="parser">解析器标识。/ Parser identifier.</param>
    /// <param name="version">Minecraft 版本。/ Minecraft version.</param>
    /// <param name="singleTarget">是否仅允许单目标。/ Whether only single targets are allowed.</param>
    /// <param name="playersOnly">是否仅允许玩家。/ Whether only players are allowed.</param>
    /// <returns>目标选择器列表。/ List of target selectors.</returns>
    public static IReadOnlyList<string> TargetSelectors(
        string parser, string version, bool singleTarget = false, bool playersOnly = false
    )
    {
        if (parser is not ("minecraft:entity" or "minecraft:game_profile" or "minecraft:score_holder"))
            return [];
        playersOnly |= parser == "minecraft:game_profile";
        var selectors = new List<string> { "@p", "@r", "@s" };
        if (!singleTarget)
        {
            selectors.Add("@a");
            if (!playersOnly)
                selectors.Add("@e");
        }
        if (!playersOnly && Version.TryParse(version, out var release) && release >= new Version(1, 21))
            selectors.Add("@n");
        return selectors;
    }

    /// <summary>
    /// 根据表单字段名称返回对应的注册表（如 Item ID → item）。
    /// </summary>
    /// <summary>
    /// Returns the corresponding registry for a form field name
    /// (e.g. Item ID → item).
    /// </summary>
    /// <param name="field">字段名称。/ Field name.</param>
    /// <returns>注册表名称；无对应注册表时返回 null。/ Registry name; null when there is no corresponding registry.</returns>
    public static string? RegistryForField(string field) => field switch
    {
        "Item ID" => "item",
        "Effect ID" => "mob_effect",
        "Block ID" => "block",
        "Entity ID" => "entity_type",
        _ => null,
    };

    /// <summary>
    /// 根据解析器类型（及可选的注册表/参数名）返回对应的注册表。
    /// </summary>
    /// <summary>
    /// Returns the corresponding registry based on the parser type
    /// (and optional registry/argument name).
    /// </summary>
    /// <param name="parser">解析器标识。/ Parser identifier.</param>
    /// <param name="registry">命令树中声明的注册表（可为 null）。/ Registry declared in the command tree (nullable).</param>
    /// <param name="argument">参数名称（用于 resource_location 消歧）。/ Argument name (for resource_location disambiguation).</param>
    /// <returns>注册表名称；无法确定时返回 null。/ Registry name; null when undeterminable.</returns>
    public static string? RegistryForArgument(string parser, string? registry, string? argument = null) => parser switch
    {
        "minecraft:item_stack" or "minecraft:item_predicate" => "item",
        "minecraft:mob_effect" => "mob_effect",
        "minecraft:block_state" or "minecraft:block_predicate" => "block",
        "minecraft:entity_summon" => "entity_type",
        "minecraft:particle" => "particle_type",
        "minecraft:item_enchantment" => "enchantment",
        "minecraft:loot_table" => "loot_table",
        "minecraft:dialog" => "dialog",
        "minecraft:resource_location" when argument == "advancement" => "advancement",
        "minecraft:resource_location" when argument == "recipe" => "recipe",
        "minecraft:resource_location" when argument == "sound" => "sound_event",
        "minecraft:resource_location" when argument == "template" => "structure",
        _ when registry != null && registry.StartsWith("minecraft:", StringComparison.Ordinal)
            && ValidRegistry(registry["minecraft:".Length..]) => registry["minecraft:".Length..],
        _ => null,
    };

    /// <summary>
    /// 注册表选项：ID、本地化名称与描述。
    /// </summary>
    /// <summary>
    /// Registry choice: ID, localized name, and description.
    /// </summary>
    public sealed record Choice(string Id, string Name, string Description = "")
    {
        public override string ToString() => (Name == Id || Id.Length == 0 ? Name : $"{Name} · {Id}")
            + (Description.Length == 0 ? "" : Environment.NewLine + Description);
    }

    // 语言文件缓存：按（版本, 语言）键缓存已加载的语言名称字典。
    // Language file cache: caches loaded language name dictionaries keyed by
    // (version, language).
    static readonly System.Collections.Concurrent.ConcurrentDictionary<(string Version, string Language),
        IReadOnlyDictionary<string, string>> Languages = new();

    /// <summary>
    /// 加载指定版本与语言的本地化语言文件（带缓存），
    /// 从 mcmeta GitHub 仓库获取 assets/minecraft/lang 下的 JSON。
    /// </summary>
    /// <summary>
    /// Loads the localized language file for the given version and language
    /// (with caching), fetching the JSON from assets/minecraft/lang in the
    /// mcmeta GitHub repository.
    /// </summary>
    /// <param name="core">启动器核心服务（提供 HTTP 客户端）。/ Launcher core service (provides HTTP client).</param>
    /// <param name="version">Minecraft 版本。/ Minecraft version.</param>
    /// <param name="language">语言代码（如 "zh_cn"）。/ Language code (e.g. "zh_cn").</param>
    /// <param name="ct">取消令牌。/ Cancellation token.</param>
    /// <returns>语言键值字典。/ Language key-value dictionary.</returns>
    public static async Task<IReadOnlyDictionary<string, string>> LoadLanguage(
        LauncherCore core, string version, string language, CancellationToken ct
    )
    {
        var key = (Version: version.ToLowerInvariant(), Language: language.ToLowerInvariant());
        if (Languages.TryGetValue(key, out var cached))
            return cached;
        var data = await core.Json(
            $"https://raw.githubusercontent.com/misode/mcmeta/{Uri.EscapeDataString(key.Version)}-assets-json/assets/minecraft/lang/{Uri.EscapeDataString(key.Language)}.json",
            ct
        );
        var names = data.AsObject().Where(pair => pair.Value is System.Text.Json.Nodes.JsonValue)
            .ToDictionary(pair => pair.Key, pair => pair.Value!.GetValue<string>(), StringComparer.Ordinal);
        return Languages.GetOrAdd(key, names);
    }

    /// <summary>
    /// 将注册表 ID 转换为本地化选项：
    /// 根据注册表类型构造语言键（item./block./entity. 等前缀），
    /// 优先使用语言文件中的名称，回退到翻译函数或原始 ID。
    /// </summary>
    /// <summary>
    /// Converts a registry ID into a localized choice:
    /// constructs language keys based on the registry type
    /// (item./block./entity. prefixes, etc.), prefers the name from the
    /// language file, falling back to the translate function or the raw ID.
    /// </summary>
    /// <param name="id">注册表 ID（如 "minecraft:stone"）。/ Registry ID (e.g. "minecraft:stone").</param>
    /// <param name="registry">注册表名称。/ Registry name.</param>
    /// <param name="names">语言键值字典。/ Language key-value dictionary.</param>
    /// <param name="translate">翻译函数（用于回退）。/ Translate function (for fallback).</param>
    /// <returns>本地化选项。/ Localized choice.</returns>
    public static Choice LocalizedChoice(
        string id, string registry, IReadOnlyDictionary<string, string> names, Func<string, string> translate
    )
    {
        if (registry == "nbt_value")
        {
            var nameKey = id.Length == 0 ? "Empty text" : "NBT value." + id;
            var display = translate(nameKey);
            return new(id, display == nameKey && id.Length > 0 ? id : display);
        }
        var token = id.StartsWith('#') ? id[1..] : id;
        var parts = token.Split(':', 2);
        var path = parts[^1];
        var resource = (parts.Length == 2 ? parts[0] : "minecraft") + "." + path.Replace('/', '.');
        string[] keys = registry switch
        {
            "item" or "recipe" => ["item." + resource, "block." + resource],
            "advancement" => ["advancements." + path.Replace('/', '.') + ".title"],
            "sound_event" => ["subtitles." + path],
            "block" => ["block." + resource],
            "mob_effect" => ["effect." + resource],
            "entity_type" => ["entity." + resource],
            "worldgen/biome" => ["biome." + resource],
            "enchantment" => ["enchantment." + resource],
            "attribute" => ["attribute.name." + path],
            "stat_type" or "custom_stat" => ["stat." + resource],
            "painting_variant" => ["painting." + resource + ".title"],
            "gamerule" => ["gamerule." + path, "gamerule." + resource, "gamerule." + SnakeToCamel(path)],
            _ => [],
        };
        var labelKey = registry switch
        {
            "nbt" => "NBT." + path,
            "data_component_type" => "Item component." + path,
            _ => path,
        };
        var fallback = translate(labelKey);
        if (fallback == labelKey && registry == "data_component_type")
            fallback = translate(path);
        if (fallback == labelKey || fallback == path)
            fallback = id;
        var name = keys.Select(key => names.GetValueOrDefault(key)).FirstOrDefault(value => value != null)
            ?? fallback;
        var description = registry == "advancement"
            ? names.GetValueOrDefault("advancements." + path.Replace('/', '.') + ".description") ?? ""
            : registry == "gamerule"
            ? keys.Select(key => names.GetValueOrDefault(key + ".description")).FirstOrDefault(value => value != null) ?? ""
            : "";
        return new(id, name, description);
    }

    /// <summary>
    /// 加载指定成就的判定条件列表（criteria 键名）：
    /// 从 mcmeta 仓库获取成就定义 JSON，1.21 之前使用 advancements 目录，
    /// 之后使用 advancement 目录。
    /// </summary>
    /// <summary>
    /// Loads the criteria list (criteria key names) for a given advancement:
    /// fetches the advancement definition JSON from the mcmeta repository;
    /// uses the advancements directory before 1.21 and the advancement
    /// directory afterwards.
    /// </summary>
    /// <param name="core">启动器核心服务（提供 HTTP 客户端）。/ Launcher core service (provides HTTP client).</param>
    /// <param name="version">Minecraft 版本。/ Minecraft version.</param>
    /// <param name="advancement">成就 ID（如 "minecraft:story/root"）。/ Advancement ID (e.g. "minecraft:story/root").</param>
    /// <param name="ct">取消令牌。/ Cancellation token.</param>
    /// <returns>判定条件键名列表（按字母排序）。/ List of criteria key names (alphabetically sorted).</returns>
    public static async Task<IReadOnlyList<string>> LoadAdvancementCriteria(
        LauncherCore core, string version, string advancement, CancellationToken ct
    )
    {
        var parts = advancement.Split(':', 2);
        var nameSpace = parts.Length == 2 ? parts[0] : "minecraft";
        var path = parts[^1];
        // 命名空间与路径段校验：防止路径穿越。
        // Namespace and path segment validation: prevents path traversal.
        if (!System.Text.RegularExpressions.Regex.IsMatch(nameSpace, @"\A[a-z0-9_.-]+\z")
            || path.Split('/').Any(part => part is "." or ".."
                || !System.Text.RegularExpressions.Regex.IsMatch(part, @"\A[a-z0-9_.-]+\z")))
            return [];
        var folder = Version.TryParse(version, out var release) && release < new Version(1, 21)
            ? "advancements" : "advancement";
        var versionTag = Uri.EscapeDataString(version.ToLowerInvariant());
        var definition = await core.Json(
            $"https://raw.githubusercontent.com/misode/mcmeta/{versionTag}-data-json/data/{nameSpace}/{folder}/{path}.json",
            ct
        );
        return definition["criteria"] is System.Text.Json.Nodes.JsonObject criteria
            ? criteria.Select(pair => pair.Key).OrderBy(key => key, StringComparer.Ordinal).ToArray()
            : [];
    }

    // 蛇形命名转驼峰命名（用于 gamerule 语言键回退）。
    // Converts snake_case to camelCase (for gamerule language key fallback).
    static string SnakeToCamel(string value) =>
        System.Text.RegularExpressions.Regex.Replace(value, "_([a-z])", match => match.Groups[1].Value.ToUpperInvariant());

    // 校验注册表名称是否合法（仅允许小写字母数字下划线及 / 分隔）。
    // Validates whether a registry name is legal (only lowercase alphanumerics,
    // underscores, and / separators allowed).
    static bool ValidRegistry(string registry) =>
        System.Text.RegularExpressions.Regex.IsMatch(registry, @"\A[a-z0-9_]+(?:/[a-z0-9_]+)*\z");

    /// <summary>
    /// 加载指定注册表的全部 ID 列表：
    /// 从 mcmeta 仓库获取 registries 数据，nbt 注册表直接返回本地 NBT 键列表。
    /// </summary>
    /// <summary>
    /// Loads the full ID list for a given registry:
    /// fetches registries data from the mcmeta repository; the nbt registry
    /// directly returns the local NBT keys list.
    /// </summary>
    /// <param name="core">启动器核心服务（提供 HTTP 客户端）。/ Launcher core service (provides HTTP client).</param>
    /// <param name="version">Minecraft 版本。/ Minecraft version.</param>
    /// <param name="registry">注册表名称（如 "item"、"block"）。/ Registry name (e.g. "item", "block").</param>
    /// <param name="ct">取消令牌。/ Cancellation token.</param>
    /// <returns>注册表 ID 列表（带 minecraft: 前缀，按字母排序）。/ List of registry IDs (with minecraft: prefix, alphabetically sorted).</returns>
    public static async Task<IReadOnlyList<string>> Load(
        LauncherCore core, string version, string registry, CancellationToken ct
    )
    {
        if (registry == "nbt")
            return NbtKeys;
        if (!ValidRegistry(registry))
            throw new ArgumentOutOfRangeException(nameof(registry));
        var data = await core.Json(
            $"https://raw.githubusercontent.com/misode/mcmeta/{Uri.EscapeDataString(version.ToLowerInvariant())}-registries/{registry}/data.json",
            ct
        );
        return data.Items().Select(node => node?.GetValue<string>() ?? "")
            .Where(id => id.Length > 0)
            .Select(id => id.Contains(':') ? id : "minecraft:" + id)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();
    }
}
