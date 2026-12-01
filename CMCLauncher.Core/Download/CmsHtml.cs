// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// CMS（Creative Mechanic Server）HTML 解析器：
// 从 CMS 网站的列表页、详情页与下载页中提取蓝图信息，
// 并检测 Cloudflare 等浏览器验证挑战。
//
// CMS (Creative Mechanic Server) HTML parser:
// extracts blueprint information from the CMS website's list, detail, and
// download pages, and detects browser verification challenges such as
// Cloudflare.
// ============================================================================

using System.Globalization;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace CMCLauncher;

/// <summary>
/// CMS 蓝图文件条目：Id、名称与尺寸。
/// </summary>
/// <summary>
/// CMS blueprint file entry: Id, name, and size.
/// </summary>
public sealed record CmsFile(string Id, string Name, string Size);

/// <summary>
/// CMS 蓝图详情页解析结果：入口条目、文件列表与注释。
/// </summary>
/// <summary>
/// CMS blueprint detail page parse result: entry, file list, and note.
/// </summary>
public sealed record CmsDetail(Blueprint Entry, IReadOnlyList<CmsFile> Files, string Note);

/// <summary>
/// CMS 列表页解析结果：条目列表、当前页、总页数、总结果数与是否过期。
/// </summary>
/// <summary>
/// CMS list page parse result: item list, current page, total pages, total
/// result count, and whether it is stale.
/// </summary>
public sealed record CmsPage(
    IReadOnlyList<Blueprint> Items,
    int Page,
    int Pages,
    int? Total,
    bool Stale = false
);

/// <summary>
/// CMS（Creative Mechanic Server）HTML 解析器：
/// 从 CMS 网站的列表页、详情页与下载页中提取蓝图信息，
/// 并检测 Cloudflare 等浏览器验证挑战。
/// </summary>
/// <summary>
/// CMS (Creative Mechanic Server) HTML parser:
/// extracts blueprint information from the CMS website's list, detail, and
/// download pages, and detects browser verification challenges such as
/// Cloudflare.
/// </summary>
public static class CmsHtml
{
    // 解析 HTML 为文档；若检测到浏览器验证挑战则抛出异常。
    // Parses HTML into a document; throws if a browser verification challenge is detected.
    static IDocument Document(string html)
    {
        if (IsChallenge(html))
            throw new IOException("CMS requires browser verification. Open the CMS website.");
        return new HtmlParser().ParseDocument(html);
    }

    /// <summary>
    /// 检测页面是否为 Cloudflare / reCAPTCHA / hCaptcha 等浏览器验证挑战页。
    /// </summary>
    /// <summary>
    /// Detects whether the page is a browser verification challenge page
    /// (Cloudflare / reCAPTCHA / hCaptcha, etc.).
    /// </summary>
    /// <param name="text">页面文本。/ Page text.</param>
    /// <returns>是否为验证挑战页。/ Whether it is a verification challenge page.</returns>
    public static bool IsChallenge(string text) =>
        text.Contains("cf-chl-", StringComparison.OrdinalIgnoreCase)
        || text.Contains("Just a moment", StringComparison.OrdinalIgnoreCase)
        || text.Contains("challenge-form", StringComparison.OrdinalIgnoreCase)
        || text.Contains("g-recaptcha", StringComparison.OrdinalIgnoreCase)
        || text.Contains("h-captcha", StringComparison.OrdinalIgnoreCase)
        || text.Contains("cf-turnstile", StringComparison.OrdinalIgnoreCase)
        || text.Contains("Verify you are human", StringComparison.OrdinalIgnoreCase);

    // 提取元素的纯文本（折叠空白并去除首尾空格）。
    // Extracts the plain text of an element (collapses whitespace and trims).
    static string Plain(IElement? element) =>
        Regex
            .Replace(
                element?.TextContent ?? "",
                @"\s+",
                " ",
                RegexOptions.None,
                TimeSpan.FromMilliseconds(100)
            )
            .Trim();

    // 从卡片中按选择器提取字段文本，并去除指定前缀（如"作者："）。
    // Extracts field text from a card by selector, removing a given prefix
    // (e.g. "作者：").
    static string Field(IElement card, string selector, string prefix) =>
        Plain(card.QuerySelector(selector)).Replace(prefix, "").Trim();

    /// <summary>
    /// 从 HTML 中提取 CSRF token；未找到时抛出异常。
    /// </summary>
    /// <summary>
    /// Extracts the CSRF token from HTML; throws if not found.
    /// </summary>
    /// <param name="html">页面 HTML。/ Page HTML.</param>
    /// <returns>CSRF token。/ The CSRF token.</returns>
    public static string Csrf(string html) =>
        Document(html).QuerySelector("input[name=csrfmiddlewaretoken]")?.GetAttribute("value")
        ?? throw new IOException("CMS session could not be initialized. Open the CMS website.");

    /// <summary>
    /// 解析 CMS 列表页：提取蓝图卡片（标题、封面、作者、下载量、版本、尺寸）与分页信息。
    /// </summary>
    /// <summary>
    /// Parses a CMS list page: extracts blueprint cards (title, cover, author,
    /// download count, versions, size) and pagination info.
    /// </summary>
    /// <param name="html">列表页 HTML。/ List page HTML.</param>
    /// <param name="page">当前页码。/ Current page number.</param>
    /// <returns>解析后的列表页结果。/ The parsed list page result.</returns>
    public static CmsPage List(string html, int page)
    {
        var document = Document(html);
        var cards = document
            .QuerySelectorAll("a[href]")
            .Where(a =>
                a.ClassList.Contains("list_result")
                && Regex.IsMatch(
                    a.GetAttribute("href") ?? "",
                    @"^/detail/\d+/$",
                    RegexOptions.None,
                    TimeSpan.FromMilliseconds(100)
                )
            )
            .ToArray();
        var text = Plain(document.Body);
        var meta = Regex.Match(
            text,
            @"(\d+)\s*个结果(?:[，,]\s*(\d+)\s*页)?",
            RegexOptions.None,
            TimeSpan.FromMilliseconds(100)
        );
        if (cards.Length == 0 && !meta.Success)
            throw new IOException(
                "CMS page structure changed or could not be parsed. Open the CMS website."
            );
        int? total =
            meta.Success && int.TryParse(meta.Groups[1].Value, out var count) ? count : null;
        var pages =
            meta.Groups[2].Success && int.TryParse(meta.Groups[2].Value, out var parsed)
                ? parsed
                : Math.Max(1, ((total ?? 0) + 19) / 20);
        var entries = cards
            .Select(card =>
            {
                var href = card.GetAttribute("href")!;
                var title = Plain(card.QuerySelector("h2.title, h2"));
                if (title.Length == 0)
                    throw new IOException("CMS blueprint title could not be parsed.");
                var cover =
                    card.QuerySelector("img[src^='/upload/post/']")?.GetAttribute("src") ?? "";
                return new Blueprint(
                    href.Split('/')[2],
                    title,
                    Plain(card.QuerySelector(".desc")),
                    Field(card, ".author", "作者："),
                    "https://www.creativemechanicserver.com" + href,
                    cover.Length == 0 ? "" : "https://www.creativemechanicserver.com" + cover,
                    Downloads: Field(card, ".download", "下载量："),
                    Versions: string.Join(
                        " · ",
                        card.QuerySelectorAll(".version .t").Select(Plain)
                    ),
                    Size: Field(card, ".size", "尺寸：")
                );
            })
            .ToArray();
        return new(entries, page, Math.Max(page, pages), total);
    }

    /// <summary>
    /// 解析 CMS 详情页：提取文件列表（Id、名称、尺寸）与"注释"段落。
    /// </summary>
    /// <summary>
    /// Parses a CMS detail page: extracts the file list (Id, name, size) and
    /// the "注释" (note) section.
    /// </summary>
    /// <param name="entry">蓝图入口条目。/ The blueprint entry.</param>
    /// <param name="html">详情页 HTML。/ Detail page HTML.</param>
    /// <returns>解析后的详情页结果。/ The parsed detail page result.</returns>
    public static CmsDetail Detail(Blueprint entry, string html)
    {
        var document = Document(html);
        var files = document
            .QuerySelectorAll("a[href]")
            .Where(a =>
                Regex.IsMatch(
                    a.GetAttribute("href") ?? "",
                    @"^/download/\d+/$",
                    RegexOptions.None,
                    TimeSpan.FromMilliseconds(100)
                )
            )
            .Select(a =>
            {
                var parent = a.ParentElement;
                var parts =
                    parent
                        ?.Children.Where(c => c.LocalName == "div")
                        .Select(Plain)
                        .Where(s => s.Length > 0)
                        .ToArray() ?? [];
                return new CmsFile(
                    a.GetAttribute("href")!.Split('/')[2],
                    parts.FirstOrDefault() ?? Plain(a),
                    parts.FirstOrDefault(t => t.StartsWith("尺寸")) ?? ""
                );
            })
            .DistinctBy(f => f.Id)
            .ToArray();
        if (files.Length == 0)
            throw new IOException("CMS blueprint files could not be parsed. Open the CMS website.");
        var heading = document.QuerySelectorAll("h4").FirstOrDefault(h => Plain(h) == "注释");
        var note = heading?.NextElementSibling;
        if (note?.LocalName == "hr")
            note = note.NextElementSibling;
        return new(entry, files, Plain(note));
    }

    /// <summary>
    /// 解析 CMS 下载页：提取蓝图文件的下载 URL 与文件名，并校验文件名安全性。
    /// </summary>
    /// <summary>
    /// Parses a CMS download page: extracts the blueprint file's download URL
    /// and filename, and validates filename safety.
    /// </summary>
    /// <param name="html">下载页 HTML。/ Download page HTML.</param>
    /// <returns>下载 URL 与文件名。/ The download URL and filename.</returns>
    public static (Uri Url, string Name) FileLink(string html)
    {
        var document = Document(html);
        var link =
            document
                .QuerySelectorAll("a[href]")
                .FirstOrDefault(a =>
                    a.GetAttribute("href")!
                        .StartsWith("/upload/blueprint/", StringComparison.Ordinal)
                )
            ?? throw new IOException(
                "CMS download link could not be parsed. Open the CMS website."
            );
        var uri = new Uri(
            new Uri("https://www.creativemechanicserver.com"),
            link.GetAttribute("href")
        );
        var name = Uri.UnescapeDataString(
            link.GetAttribute("download") ?? Path.GetFileName(uri.LocalPath)
        );
        if (string.IsNullOrWhiteSpace(name))
            name = Path.GetFileName(uri.LocalPath);
        if (
            Path.GetFileName(name) != name
            || name.Contains('\\')
            || string.IsNullOrWhiteSpace(name)
            || name is "." or ".."
            || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
        )
            throw new IOException("CMS returned an unsafe filename.");
        return (uri, name);
    }
}
