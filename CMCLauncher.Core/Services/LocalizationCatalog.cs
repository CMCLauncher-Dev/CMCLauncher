// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 本地化目录：管理界面语言、本地化规则与语言包，用于界面文本翻译。
//
// Localization  catalog:  manages  interface  languages,  localization  rules, 
// and  language  packs,  used  for  UI  text  translation.
// ============================================================================

// ============================================================================
// 本地化目录：加载并合并程序集内嵌与外部的语言包，
// 提供词条翻译与占位符格式化能力。
// Localization catalog: loads and merges assembly-embedded and external
// language packs, providing string translation and placeholder formatting.
// ============================================================================

using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CMCLauncher;

// 一个界面语言选项：语言代码（如 zh_cn）与显示名称。
// An interface language option: language code (e.g. zh_cn) and display name.
public sealed record InterfaceLanguage(string Code, string DisplayName)
{
    public override string ToString() => DisplayName;
}

// 外部 JSON 覆盖随程序集附带的默认词条；损坏的语言包不会阻止启动。
// External JSON overrides the default strings bundled with the assembly;
// corrupted language packs do not prevent startup.
public sealed class LocalizationCatalog
{
    // 前缀替换规则：把词条 key 的 Source 前缀替换为 Target 前缀。
    // Prefix replacement rule: replaces the Source prefix of a string key
    // with the Target prefix.
    sealed class Prefix
    {
        public string Source { get; set; } = "";
        public string Target { get; set; } = "";
    }

    // 正则翻译规则：对动态 key（如带 ID 的词条）做模式匹配与替换。
    // Regex translation rule: performs pattern matching and replacement for
    // dynamic keys (e.g. strings with IDs).
    sealed class Rule
    {
        [System.Text.Json.Serialization.JsonIgnore]
        public Regex Matcher { get; set; } = null!;
        public string Pattern { get; set; } = "";
        public string Replacement { get; set; } = "";
        public Dictionary<string, string>? Replacements { get; set; }
        public Dictionary<string, Dictionary<string, string>>? Captures { get; set; }
    }

    // 一个语言包：代码、显示名、词条表、别名表、前缀规则与正则规则。
    // A language pack: code, display name, string table, alias table, prefix
    // rules, and regex rules.
    sealed class Pack
    {
        public string Code { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public Dictionary<string, string> Strings { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, string>? Aliases { get; set; }
        public List<Prefix>? Prefixes { get; set; }
        public List<Rule>? Rules { get; set; }
    }

    Dictionary<string, string> aliases = new(StringComparer.Ordinal);
    Dictionary<string, string> defaultStrings = new(StringComparer.Ordinal);
    readonly string directory;
    readonly Action<string>? diagnostic;

    sealed record PackSource(string Code, string DisplayName, Lazy<Pack> Content);

    Dictionary<string, PackSource> packs = new(StringComparer.OrdinalIgnoreCase);
    static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    static bool ValidCode(string code) => Regex.IsMatch(code, "^[a-z]{2}_[a-z]{2}$");

    // 初始化时清理过期副本并建立语言索引。
    // Initialization removes stale copies and indexes available languages.
    public LocalizationCatalog(string directory, Action<string>? diagnostic = null)
    {
        this.directory = directory;
        this.diagnostic = diagnostic;
        BundledResources.RemoveStaleCopies(directory, "Locales", diagnostic);
        Reload();
    }

    // 常用语言置顶，后续按语言代码排列，趣味语言收在列表末尾。
    // Common languages are pinned to the top, followed by languages sorted by
    // code, with novelty languages at the end of the list.
    public IReadOnlyList<InterfaceLanguage> Languages =>
        packs
            .Values.OrderBy(p =>
                p.Code == "en_us" ? 0
                : p.Code == "zh_cn" ? 1
                : p.Code is "zh_tw" or "zh_wy" ? 2
                : p.Code is "en_bs" or "lo_ls" ? 4
                : 3
            )
            .ThenBy(p => p.Code, StringComparer.Ordinal)
            .Select(p => new InterfaceLanguage(p.Code, p.DisplayName))
            .ToArray();

    // 重新加载语言包：先读程序集内嵌的默认词条，
    // 再合并 Default/ 自带语言包与外层用户语言包（后者覆盖前者）。
    // Reloads language packs: first reads the assembly-embedded default
    // strings, then merges the Default/ bundled packs with the outer user
    // packs (the latter overrides the former).
    public void Reload()
    {
        var next = new Dictionary<string, PackSource>(StringComparer.OrdinalIgnoreCase);
        var resources = new Dictionary<string, string>(StringComparer.Ordinal);
        var assembly = typeof(LocalizationCatalog).Assembly;
        string ReadBundled(string resource)
        {
            using var stream = assembly.GetManifestResourceStream(resource)!;
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        // 列出可用语言只需要语言代码和显示名称。
        // The language list needs only the language code and display name.
        foreach (
            var resource in assembly
                .GetManifestResourceNames()
                .Where(n =>
                    n.StartsWith("CMCLauncher.Locales.", StringComparison.Ordinal)
                    && n.EndsWith(".json")
                )
        )
        {
            using var stream = assembly.GetManifestResourceStream(resource)!;
            var info =
                JsonSerializer.Deserialize<InterfaceLanguage>(stream, Options)
                ?? throw new JsonException("Empty language pack.");
            resources[info.Code] = resource;
            next[info.Code] = new(
                info.Code,
                info.DisplayName,
                new(() => Parse(ReadBundled(resource)))
            );
        }
        // 即使存在外部英文翻译，回退模板也应使用内置原文。
        // Fallback templates retain the bundled text even when external English translations exist.
        var english = next["en_us"].Content.Value;
        aliases = new(english.Aliases ?? [], StringComparer.Ordinal);
        defaultStrings = new(english.Strings, StringComparer.Ordinal);
        try
        {
            // Default/ 中的自带语言包先合并，外层的用户语言包再覆盖其中的词条。
            // Bundled packs in Default/ are merged first, then outer user packs
            // override their strings.
            foreach (var (path, isDefault) in BundledResources.JsonFiles(directory))
            {
                try
                {
                    var code = Path.GetFileNameWithoutExtension(path);
                    if (!ValidCode(code))
                        continue;
                    if (new FileInfo(path).Length > 4_000_000)
                        throw new IOException("Language pack exceeds 4 MB.");
                    var json = File.ReadAllText(path);
                    if (
                        isDefault
                        && resources.TryGetValue(code, out var original)
                        && ReadBundled(original) == json
                    )
                        continue;
                    var external = Parse(json);
                    if (external.Code != code)
                        throw new IOException("Language code does not match the filename.");
                    if (next.TryGetValue(code, out var source))
                    {
                        var bundled = source.Content.Value;
                        next[code] = source with { DisplayName = external.DisplayName };
                        foreach (var pair in external.Strings)
                            bundled.Strings[pair.Key] = pair.Value;
                        bundled.DisplayName = external.DisplayName;
                        bundled.Prefixes = external.Prefixes ?? bundled.Prefixes;
                        bundled.Rules = external.Rules ?? bundled.Rules;
                    }
                    else
                        next[code] = new(code, external.DisplayName, new(() => external));
                }
                catch (Exception ex)
                    when (ex
                            is IOException
                                or UnauthorizedAccessException
                                or JsonException
                                or ArgumentException
                    )
                {
                    diagnostic?.Invoke(
                        "Language pack ignored: "
                            + Path.GetRelativePath(directory, path)
                            + " · "
                            + ex.Message
                    );
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            diagnostic?.Invoke("Language directory unavailable: " + ex.Message);
        }
        packs = next;
    }

    // 解析并校验语言包 JSON（代码格式、显示名、词条、规则合法性）。
    // Parses and validates a language pack JSON (code format, display name,
    // strings, and rule validity).
    static Pack Parse(string json)
    {
        var pack =
            JsonSerializer.Deserialize<Pack>(json, Options)
            ?? throw new JsonException("Empty language pack.");
        if (
            !ValidCode(pack.Code)
            || string.IsNullOrWhiteSpace(pack.DisplayName)
            || pack.Strings == null
            || pack.Strings.Any(p => p.Value == null)
        )
            throw new JsonException("Invalid language pack metadata or strings.");
        foreach (var rule in pack.Rules ?? [])
        {
            if (string.IsNullOrEmpty(rule.Pattern) || rule.Replacement == null)
                throw new JsonException("Invalid translation rule.");
            // 加载时校验并保留匹配器，避免每次翻译都重新构造正则。
            // Validate and retain the matcher at load time for reuse during translation.
            rule.Matcher = new Regex(
                rule.Pattern,
                RegexOptions.CultureInvariant,
                TimeSpan.FromMilliseconds(100)
            );
        }
        if (pack.Prefixes?.Any(p => string.IsNullOrEmpty(p.Source) || p.Target == null) == true)
            throw new JsonException("Invalid translation prefix.");
        return pack;
    }

    Pack? TryGetPack(PackSource source)
    {
        try
        {
            return source.Content.Value;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            diagnostic?.Invoke("Language pack unavailable: " + source.Code + " · " + ex.Message);
            return null;
        }
    }

    // 翻译词条：先查别名与词条表，再依次尝试正则规则与前缀规则，
    // 都没有时回退到英文词条，最后原样返回 key。
    // Translates a string: first checks aliases and the string table, then
    // tries regex rules and prefix rules in order; falls back to the English
    // string when none match, and finally returns the key as-is.
    public string Translate(string language, string key)
    {
        language ??= "en_us";
        key = aliases.GetValueOrDefault(key, key);
        if (!packs.ContainsKey(language))
            language = "en_us";
        if (packs.TryGetValue(language, out var source) && TryGetPack(source) is { } pack)
        {
            if (pack.Strings.TryGetValue(key, out var value))
                return value;
            foreach (var rule in pack.Rules ?? [])
            {
                try
                {
                    var regex = rule.Matcher;
                    if (!regex.IsMatch(key))
                        continue;
                    var translated = regex.Replace(
                        key,
                        match =>
                            Regex.Replace(
                                rule.Replacement,
                                @"\$(\d+)",
                                capture =>
                                {
                                    var id = capture.Groups[1].Value;
                                    var content = match.Groups[int.Parse(id)].Value;
                                    return rule.Captures?.TryGetValue(id, out var mapping) == true
                                        ? mapping
                                            .FirstOrDefault(p =>
                                                p.Key.Equals(
                                                    content,
                                                    StringComparison.OrdinalIgnoreCase
                                                )
                                            )
                                            .Value ?? content
                                        : content;
                                }
                            )
                    );
                    foreach (var pair in rule.Replacements ?? [])
                        translated = translated.Replace(
                            pair.Key,
                            pair.Value,
                            StringComparison.Ordinal
                        );
                    return translated;
                }
                catch (RegexMatchTimeoutException)
                {
                    diagnostic?.Invoke("Translation rule timed out.");
                }
            }
            foreach (var prefix in pack.Prefixes ?? [])
                if (key.StartsWith(prefix.Source, StringComparison.Ordinal))
                    return prefix.Target + key[prefix.Source.Length..];
        }
        var english =
            packs.TryGetValue("en_us", out var fallback)
            && fallback.Content.Value.Strings.TryGetValue(key, out var original)
            ? original
            : key;
        return language.Equals("en_bs", StringComparison.OrdinalIgnoreCase)
            ? UpsideDownEnglish.Transform(english)
            : english;
    }

    // 翻译并按目标语言文化格式化占位符；格式错误时回退英文模板，仍失败则返回 key。
    // Translates and formats placeholders using the target language culture;
    // falls back to the English template on format errors, and returns the key
    // if that also fails.
    public string Format(string language, string key, params object?[] values)
    {
        language ??= "en_us";
        CultureInfo culture;
        try
        {
            culture = CultureInfo.GetCultureInfo(language.Replace('_', '-'));
        }
        catch (CultureNotFoundException)
        {
            culture = CultureInfo.InvariantCulture;
        }
        try
        {
            return string.Format(culture, Translate(language, key), values);
        }
        catch (FormatException)
        {
            diagnostic?.Invoke("Invalid translation placeholders: " + key);
            try
            {
                return string.Format(
                    culture,
                    defaultStrings.GetValueOrDefault(aliases.GetValueOrDefault(key, key), key),
                    values
                );
            }
            catch (FormatException)
            {
                return key;
            }
        }
    }
}