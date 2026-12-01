// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 物品 NBT 标签编辑器（CommandGenerator 的 partial 部分）：定义 NBT 标签
// 类型与树形结构，负责将用户填写的标签/附魔转换为版本感知的 SNBT 文本
// （1.20.5 前为 NBT 复合结构，之后为物品组件列表）。
//
// Item NBT tag editor (partial part of CommandGenerator): defines NBT tag
// types and the tree structure, and converts user-entered tags/enchantments
// into version-aware SNBT text (NBT compound before 1.20.5, item component
// list afterwards).
// ============================================================================

using System.Globalization;
using System.Text.RegularExpressions;

namespace CMCLauncher;

// NBT 标签类型：字符串、字节、短整型、整型、长整型、浮点、双精度、
// 复合、列表、字节数组、整型数组、长整型数组。
// NBT tag types: string, byte, short, int, long, float, double,
// compound, list, byte array, int array, long array.
public enum ItemTagType
{
    String,
    Byte,
    Short,
    Int,
    Long,
    Float,
    Double,
    Compound,
    List,
    ByteArray,
    IntArray,
    LongArray,
}

// 一条附魔：附魔 ID 与等级。
// A single enchantment: enchantment ID and level.
public sealed class ItemEnchantment
{
    public string Id { get; set; } = "";
    public int Level { get; set; } = 1;
}

// 一个 NBT 标签节点：键、值、类型、子节点列表；
// 当键为附魔字段时，Enchantments 保存用户填写的附魔行。
// A single NBT tag node: key, value, type, and child list;
// when the key is an enchantment field, Enchantments holds the
// user-entered enchantment rows.
public sealed class ItemTag
{
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
    public ItemTagType Type { get; set; }
    public List<ItemTag> Children { get; } = [];
    public List<ItemEnchantment>? Enchantments { get; set; }
}

// 物品 NBT 标签编辑器（CommandGenerator 的 partial 部分）：
// 将用户填写的标签/附魔转换为版本感知的 SNBT 文本。
// Item NBT tag editor (partial part of CommandGenerator): converts
// user-entered tags/enchantments into version-aware SNBT text.
public static partial class CommandGenerator
{
    // 判断指定版本是否使用物品组件（1.20.5 起）。
    // Determines whether the given release uses item components
    // (1.20.5 and later).
    public static bool UsesItemComponents(string release) => Release(release) >= ItemComponents;

    // 旧版（扁平化之前）附魔的数字 ID 映射：附魔名 → (数字 ID, 引入版本 minor)。
    // Numeric ID mapping for legacy (pre-flattening) enchantments:
    // enchantment name → (numeric ID, introducing version minor).
    static readonly Dictionary<string, (int Id, int Minor)> NumericEnchantments = new()
    {
        ["protection"] = (0, 8), ["fire_protection"] = (1, 8), ["feather_falling"] = (2, 8),
        ["blast_protection"] = (3, 8), ["projectile_protection"] = (4, 8), ["respiration"] = (5, 8),
        ["aqua_affinity"] = (6, 8), ["thorns"] = (7, 8), ["depth_strider"] = (8, 8),
        ["frost_walker"] = (9, 9), ["binding_curse"] = (10, 11),
        ["sharpness"] = (16, 8), ["smite"] = (17, 8), ["bane_of_arthropods"] = (18, 8),
        ["knockback"] = (19, 8), ["fire_aspect"] = (20, 8), ["looting"] = (21, 8),
        ["sweeping"] = (22, 11), ["efficiency"] = (32, 8), ["silk_touch"] = (33, 8),
        ["unbreaking"] = (34, 8), ["fortune"] = (35, 8), ["power"] = (48, 8),
        ["punch"] = (49, 8), ["flame"] = (50, 8), ["infinity"] = (51, 8),
        ["luck_of_the_sea"] = (61, 8), ["lure"] = (62, 8), ["mending"] = (70, 9),
        ["vanishing_curse"] = (71, 11),
    };

    // 返回旧版（1.14 之前）附魔的可选 ID 列表；1.14 及以后返回 null（使用命名 ID）。
    // Returns the list of legacy (pre-1.14) enchantment ID choices;
    // returns null for 1.14 and later (named IDs are used).
    public static IReadOnlyList<string>? LegacyEnchantmentChoices(string release)
    {
        var version = Release(release);
        if (version >= new Version(1, 14))
            return null;
        var choices = NumericEnchantments.Where(pair => pair.Value.Minor <= version.Minor)
            .Select(pair => "minecraft:" + pair.Key);
        if (version >= Flattening)
            choices = choices.Concat(new[] { "minecraft:loyalty", "minecraft:impaling", "minecraft:riptide", "minecraft:channeling" });
        return choices.ToArray();
    }

    // 返回附魔等级上限：物品组件版本为 255，旧版为 short.MaxValue。
    // Returns the maximum enchantment level: 255 for item component
    // versions, short.MaxValue for older versions.
    public static int MaxEnchantmentLevel(string release) =>
        UsesItemComponents(release) ? 255 : short.MaxValue;

    // 判断键是否为附魔字段：物品组件版本使用 enchantments/stored_enchantments，
    // 旧版使用 ench/Enchantments/StoredEnchantments。
    // Determines whether the key is an enchantment field: item component
    // versions use enchantments/stored_enchantments, older versions use
    // ench/Enchantments/StoredEnchantments.
    public static bool IsItemEnchantmentField(string key, bool components) => components
        ? key.Trim() is "enchantments" or "minecraft:enchantments" or "stored_enchantments" or "minecraft:stored_enchantments"
        : key.Trim() is "ench" or "Enchantments" or "StoredEnchantments";

    // 将附魔字段物化为对应版本的 NBT 结构：
    // 物品组件版本为复合（1.21.5 前带 levels 子复合），旧版为列表（扁平化前用数字 ID）。
    // Materializes an enchantment field into the version-appropriate NBT
    // structure: a compound for item component versions (with a levels
    // sub-compound before 1.21.5), a list for older versions (numeric IDs
    // before flattening).
    static ItemTag MaterializeEnchantments(ItemTag source, Version version)
    {
        if (source.Enchantments is not { } choices
            || !IsItemEnchantmentField(source.Key, version >= ItemComponents))
            return source;

        var component = version >= ItemComponents;
        var stored = source.Key.Trim() is "StoredEnchantments" or "stored_enchantments" or "minecraft:stored_enchantments";
        var key = component ? (stored ? "minecraft:stored_enchantments" : "minecraft:enchantments")
            : stored ? "StoredEnchantments" : version >= Flattening ? "Enchantments" : "ench";
        var result = new ItemTag { Key = key, Type = component ? ItemTagType.Compound : ItemTagType.List };
        var levels = result;
        if (component && version < new Version(1, 21, 5))
        {
            levels = new ItemTag { Key = "levels", Type = ItemTagType.Compound };
            result.Children.Add(levels);
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var choice in choices)
        {
            if (choice.Id.Length == 0)
                throw new ArgumentException("Choose an enchantment for each row.");
            if (!Regex.IsMatch(choice.Id, @"\A[a-z0-9_.-]+:[a-z0-9_./-]+\z") || !seen.Add(choice.Id))
                throw new ArgumentException("Each enchantment must have a unique valid ID.");
            if (choice.Level < 1 || choice.Level > (component ? 255 : short.MaxValue))
                throw new ArgumentException("Enter a valid enchantment level.");
            var level = choice.Level.ToString(CultureInfo.InvariantCulture);
            if (component)
            {
                levels.Children.Add(new ItemTag { Key = choice.Id, Type = ItemTagType.Int, Value = level });
                continue;
            }
            var id = new ItemTag { Key = "id", Type = ItemTagType.String, Value = choice.Id };
            if (version < Flattening)
            {
                if (!choice.Id.StartsWith("minecraft:", StringComparison.Ordinal)
                    || !NumericEnchantments.TryGetValue(choice.Id["minecraft:".Length..], out var legacy)
                    || legacy.Minor > version.Minor)
                    throw new ArgumentException("This enchantment is unavailable in the selected version.");
                id.Type = ItemTagType.Short;
                id.Value = legacy.Id.ToString(CultureInfo.InvariantCulture);
            }
            var record = new ItemTag { Type = ItemTagType.Compound };
            record.Children.Add(id);
            record.Children.Add(new ItemTag { Key = "lvl", Type = ItemTagType.Short, Value = level });
            result.Children.Add(record);
        }
        return result;
    }

    // 构建物品标签文本：物品组件版本生成 [组件=值,...] 列表（可含 !组件 移除项
    // 与 minecraft:custom_name），旧版生成 {键:值,...} NBT 复合（名称写入 display.Name）。
    // Builds the item tag text: item component versions produce a
    // [component=value,...] list (optionally with !component removals and
    // minecraft:custom_name), older versions produce a {key:value,...} NBT
    // compound (name written to display.Name).
    public static string BuildItemTags(string release, string name, IReadOnlyList<ItemTag> tags)
    {
        if (tags.Count == 0)
            return "";
        var version = Release(release);
        tags = tags.Select(tag => MaterializeEnchantments(tag, version)).ToArray();
        if (version >= ItemComponents)
        {
            var entries = new List<string>();
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var tag in tags)
            {
                var key = tag.Key.Trim();
                if (!Regex.IsMatch(key, @"^!?([a-z0-9_.-]+:)?[a-z0-9_./-]+$"))
                    throw new ArgumentException("Enter a valid item component ID.");
                var removal = key.StartsWith('!');
                var id = removal ? key[1..] : key;
                id = id.Contains(':') ? id : "minecraft:" + id;
                if (!keys.Add(id))
                    throw new ArgumentException("Duplicate NBT key or item component.");
                entries.Add(removal ? "!" + id : id + "=" + SerializeTag(tag));
            }
            if (name.Length != 0)
            {
                if (!keys.Add("minecraft:custom_name"))
                    throw new ArgumentException("Duplicate NBT key or item component.");
                entries.Insert(
                    0,
                    "minecraft:custom_name="
                        + (
                            version >= SnbtText
                                ? "{text:" + Quote(name) + "}"
                                : Quote(
                                    System.Text.Json.JsonSerializer.Serialize(new { text = name })
                                )
                        )
                );
            }
            return "[" + string.Join(",", entries) + "]";
        }
        var fields = TagFields(tags);
        if (name.Length != 0)
        {
            if (tags.Any(tag => tag.Key.Trim() == "display"))
                throw new ArgumentException(
                    "Set display in custom data or enter an item name, not both."
                );
            var label =
                version >= Flattening
                    ? System.Text.Json.JsonSerializer.Serialize(new { text = name })
                    : name;
            fields.Insert(0, "display:{Name:" + Quote(label) + "}");
        }
        return "{" + string.Join(",", fields) + "}";
    }

    // 将标签列表构建为 NBT 复合文本 {键:值,...}。
    // Builds a tag list into NBT compound text {key:value,...}.
    public static string BuildNbtCompound(IReadOnlyList<ItemTag> tags) =>
        "{" + string.Join(",", TagFields(tags)) + "}";

    // 将单个标签序列化为 NBT 值文本。
    // Serializes a single tag into NBT value text.
    public static string BuildNbtValue(ItemTag tag) => SerializeTag(tag);

    // 校验值对指定 NBT 类型是否合法（容器类型直接返回 false）。
    // Validates whether a value is legal for the given NBT type
    // (container types return false directly).
    public static bool IsValidNbtValue(ItemTagType type, string value)
    {
        if (IsContainer(type))
            return false;
        try
        {
            BuildNbtValue(new ItemTag { Type = type, Value = value });
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    // 将标签节点列表转换为 键:值 字段列表，校验键唯一且无控制字符。
    // Converts a list of tag nodes into key:value field entries,
    // validating that keys are unique and contain no control characters.
    static List<string> TagFields(IReadOnlyList<ItemTag> nodes)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var fields = new List<string>();
        foreach (var node in nodes)
        {
            var key = node.Key.Trim();
            if (key.Length == 0 || key.Any(char.IsControl) || !keys.Add(key))
                throw new ArgumentException("Enter a unique NBT key.");
            fields.Add(Quote(key) + ":" + SerializeTag(node));
        }
        return fields;
    }

    // 判断是否为容器类型（复合、列表、数组）。
    // Determines whether the type is a container (compound, list, array).
    public static bool IsContainer(ItemTagType type) => type >= ItemTagType.Compound;

    // 返回数组类型要求的元素类型（字节数组→字节、整型数组→整型、长整型数组→长整型）。
    // Returns the element type required by an array type (byte array → byte,
    // int array → int, long array → long).
    public static ItemTagType? RequiredElementType(ItemTagType type) =>
        type switch
        {
            ItemTagType.ByteArray => ItemTagType.Byte,
            ItemTagType.IntArray => ItemTagType.Int,
            ItemTagType.LongArray => ItemTagType.Long,
            _ => null,
        };

    // 将单个标签节点序列化为 SNBT 文本：字符串加引号、复合/列表递归、
    // 数字按类型加后缀（b/s/L/f/d）并校验范围。
    // Serializes a single tag node into SNBT text: strings are quoted,
    // compounds/lists recurse, and numbers get type suffixes (b/s/L/f/d)
    // with range validation.
    static string SerializeTag(ItemTag tag)
    {
        var type = tag.Type;
        var value = tag.Value.Trim();
        if (tag.Value.Any(char.IsControl))
            throw new ArgumentException("NBT values cannot contain control characters.");
        if (type == ItemTagType.String)
            return Quote(tag.Value);
        if (type == ItemTagType.Compound)
            return "{" + string.Join(",", TagFields(tag.Children)) + "}";
        if (IsContainer(type))
        {
            var required = RequiredElementType(type) ?? tag.Children.FirstOrDefault()?.Type;
            if (tag.Children.Any(child => child.Type != required))
                throw new ArgumentException(
                    "NBT lists and arrays must contain a single element type."
                );
            var prefix = type switch
            {
                ItemTagType.ByteArray => "B;",
                ItemTagType.IntArray => "I;",
                ItemTagType.LongArray => "L;",
                _ => "",
            };
            return "[" + prefix + string.Join(",", tag.Children.Select(SerializeTag)) + "]";
        }
        const NumberStyles integer = NumberStyles.AllowLeadingSign;
        var culture = CultureInfo.InvariantCulture;
        return type switch
        {
            ItemTagType.Byte when sbyte.TryParse(value, integer, culture, out var number) =>
                number.ToString(culture) + "b",
            ItemTagType.Short when short.TryParse(value, integer, culture, out var number) =>
                number.ToString(culture) + "s",
            ItemTagType.Int when int.TryParse(value, integer, culture, out var number) =>
                number.ToString(culture),
            ItemTagType.Long when long.TryParse(value, integer, culture, out var number) =>
                number.ToString(culture) + "L",
            ItemTagType.Float
                when float.TryParse(value, NumberStyles.Float, culture, out var number)
                    && float.IsFinite(number) => number.ToString("R", culture) + "f",
            ItemTagType.Double
                when double.TryParse(value, NumberStyles.Float, culture, out var number)
                    && double.IsFinite(number) => number.ToString("R", culture) + "d",
            _ => throw new ArgumentException("Enter a number valid for the selected NBT type."),
        };
    }
}
