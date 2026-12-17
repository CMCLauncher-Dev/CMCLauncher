// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 本地化目录测试：验证本地化目录逻辑。
//
// Localization  catalog  tests:  verify  localization  catalog  logic.
// ============================================================================

using System.Text.Json;
using CMCLauncher;

static class LocalizationCatalogTests
{
    static void Check(bool value, string message)
    {
        if (!value)
            throw new Exception(message);
    }

    public static async Task Run(string root)
    {
        Directory.CreateDirectory(root);
        var warnings = new List<string>();
        var catalog = new LocalizationCatalog(root, warnings.Add);
        Check(
            catalog.Translate("zh_cn", "Save") == "保存"
                && catalog.Translate("en_us", "Save") == "Save",
            "Bundled JSON supplies both default languages"
        );
        Check(
            catalog.Translate("en_us", "context.communityfilters.any") == "Any"
                && catalog.Translate("zh_cn", "context.communityfilters.any") == "全部",
            "Context-specific translations preserve different uses of the same source text"
        );
        Check(
            catalog.Format("en_us", "Page {0} of {1}", 2, 9) == "Page 2 of 9",
            "Parameterized messages use JSON templates"
        );
        Check(
            catalog.Translate("en_us", "下载 Java 21") == "Download Java 21",
            "Legacy prefix translations come from JSON"
        );
        Check(
            catalog.Translate("en_us", "正在识别 3 · 显示 2 项")
                == "Identifying 3 · Showing 2 items",
            "Dynamic replacement rules preserve values"
        );
        Check(
            catalog
                .Translate("en_us", "此实例使用 fabric，当前不支持安装 Mod。注意兼容性。")
                .StartsWith("This instance uses Fabric,"),
            "Capture translations normalize known loader names"
        );
        Check(
            catalog.Translate("unknown", "Save") == "Save"
                && catalog.Translate("en_us", "unknown text") == "unknown text",
            "Unknown languages and keys fall back safely"
        );
        Check(
            catalog.Languages.Any(l => l.Code == "ja_jp" && l.DisplayName == "日本語")
                && catalog.Translate("ja_jp", "Authentication server") == "認証サーバー"
                && catalog.Translate("ja_jp", "frpc") == "Frp Client",
            "Bundled Japanese is discoverable and includes account and client terminology"
        );
        Check(
            catalog.Languages.Any(l => l.Code == "zh_wy" && l.DisplayName == "文言文")
                && catalog.Translate("zh_wy", "Save") == "存之"
                && catalog.Translate("zh_wy", "Cancel") == "罢之"
                && catalog.Translate("zh_wy", "Authentication server") == "认证之服"
                && catalog.Translate("zh_wy", "Launch game") == "启其游戏"
                && catalog.Translate("zh_wy", "Logs") == "运行之日志",
            "Bundled Classical Chinese covers everyday and account terminology"
        );
        Check(
            catalog.Format("ja_jp", "Page {0} of {1}", 2, 9) == "9 ページ中 2 ページ目"
                && catalog.Format("ja_jp", "{0:N0} versions loaded", 12)
                    == "12 件のバージョンを読み込みました",
            "Japanese templates preserve reordered and numeric placeholders"
        );
        Check(
            catalog.Translate("zh_cn", "Verifying account…") == "正在验证账号…"
                && catalog.Translate("ja_jp", "Game assets") == "ゲームアセット"
                && catalog.Translate("fr_fr", "Game libraries") == "Bibliothèques du jeu"
                && catalog.Format("zh_cn", "Selected Java {0}: {1}", 21, "JDK path")
                    == "已选择 Java 21：JDK path"
                && catalog.Format("zh_tw", "The game exited during startup (code {0}). Check the game log.", -1)
                    .Contains("結束代碼為 -1"),
            "Launch stages and diagnostics use the selected language and retain runtime values"
        );
        var english = Path.Combine(root, "en_us.json");
        await File.WriteAllTextAsync(
            english,
            """{"code":"en_us","displayName":"English","strings":{"Save":"Save externally","Page {0} of {1}":"Page {99}"}}"""
        );
        catalog.Reload();
        Check(
            catalog.Translate("en_us", "Save") == "Save externally"
                && catalog.Translate("en_us", "Cancel") == "Cancel",
            "External JSON overrides translations without losing missing bundled keys"
        );
        Check(
            catalog.Format("en_us", "Page {0} of {1}", 2, 9) == "Page 2 of 9" && warnings.Count > 0,
            "Malformed placeholders fall back to the default template"
        );
        await File.WriteAllTextAsync(english, "{broken json");
        catalog.Reload();
        Check(
            catalog.Translate("en_us", "Save") == "Save",
            "Broken language files cannot prevent bundled translations from loading"
        );
        Check(
            catalog.Languages.Any(l => l.Code == "fr_fr" && l.DisplayName == "Français")
                && catalog.Languages.Any(l => l.Code == "ru_ru" && l.DisplayName == "Русский")
                && catalog.Translate("fr_fr", "Save") == "Enregistrer"
                && catalog.Translate("ru_ru", "Save") == "Сохранить",
            "Bundled French and Russian are fully translated and discoverable"
        );
        await File.WriteAllTextAsync(
            Path.Combine(root, "it_it.json"),
            """{"code":"it_it","displayName":"Italiano","strings":{"Save":"Salva"}}"""
        );
        catalog.Reload();
        Check(
            catalog.Languages.Any(l => l.Code == "it_it" && l.DisplayName == "Italiano")
                && catalog.Translate("it_it", "Save") == "Salva",
            "Additional JSON languages are discoverable"
        );
        Check(
            catalog.Translate("it_it", "context.communityfilters.any") == "Any",
            "Partial additional languages fall back to English text instead of internal resource identifiers"
        );
        await File.WriteAllTextAsync(
            english,
            """{"code":"en_us","displayName":"English","strings":{"Save":"bad override"},"rules":[{"pattern":"[","replacement":"broken"}]}"""
        );
        catalog.Reload();
        Check(
            catalog.Translate("en_us", "Save") == "Save",
            "Invalid regex rules reject an external pack atomically"
        );
        var languages = catalog.Languages.Select(l => l.Code).ToArray();
        Check(languages[0] == "en_us" && languages[1] == "zh_cn", "English is listed first");

        var bundledDirectory = BundledResources.DefaultDirectory(root);
        Directory.CreateDirectory(bundledDirectory);
        var germanJson =
            """{"code":"de_de","displayName":"Deutsch","strings":{"Save":"Speichern","Cancel":"Abbrechen"}}""";
        await File.WriteAllTextAsync(Path.Combine(bundledDirectory, "de_de.json"), germanJson);
        var userGerman = Path.Combine(root, "de_de.json");
        await File.WriteAllTextAsync(
            userGerman,
            """{"code":"de_de","displayName":"Deutsch","strings":{"Save":"Sichern"}}"""
        );
        catalog.Reload();
        Check(
            catalog.Translate("de_de", "Save") == "Sichern"
                && catalog.Translate("de_de", "Cancel") == "Abbrechen",
            "User language packs override individual Default/ strings"
        );
        File.Delete(userGerman);
        catalog.Reload();
        Check(
            catalog.Translate("de_de", "Save") == "Speichern",
            "Removing the user pack falls back to the bundled Default/ pack"
        );

        // 外层与 Default/ 或历史自带版本一致的副本视为未修改，启动时清理；用户改过的保留。
        await File.WriteAllTextAsync(userGerman, "\uFEFF" + germanJson + "\r\n");
        await using (
            var embedded = typeof(LocalizationCatalog).Assembly.GetManifestResourceStream(
                "CMCLauncher.Locales.zh_cn.json"
            )!
        )
        await using (var copy = File.Create(Path.Combine(root, "zh_cn.json")))
            await embedded.CopyToAsync(copy);
        var italian = Path.Combine(root, "it_it.json");
        var cleaned = new LocalizationCatalog(root, warnings.Add);
        Check(
            !File.Exists(userGerman)
                && !File.Exists(Path.Combine(root, "zh_cn.json"))
                && File.Exists(italian)
                && cleaned.Translate("zh_cn", "Save") == "保存",
            "Unmodified bundled language copies are removed while user packs stay"
        );
    }
}