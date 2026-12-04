// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 插件更新日志提取：从插件的 Markdown 更新日志中按版本标题切分章节，
// 并根据目标版本与已安装版本筛选出本次更新涉及的新增内容，
// 用于在插件更新时向用户展示相关变更说明。
//
// Plugin changelog extraction: splits a plugin's Markdown changelog into
// sections by version headings, and selects the entries relevant to the
// current update based on the target and installed versions, so the user
// can see the applicable changes when a plugin is updated.
// ============================================================================

using System.Text.RegularExpressions;

namespace CMCLauncher.Plugins;

public static class PluginChangelog
{
    private static readonly Regex VersionHeading = new(
        @"^ {0,3}#{1,6}[ \t]+\[?[vV]?(?<version>[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?)(?=$|[\s\]])",
        RegexOptions.CultureInvariant);
    private static readonly Regex CodeFence = new(@"^ {0,3}(\x60{3,}|~{3,})(.*)$", RegexOptions.CultureInvariant);

    public static string ForRelease(PluginDetails detail, PluginRelease target, string? installedVersion)
    {
        var upper = new SemVersion(target.Version);
        var current = installedVersion is null ? null : new SemVersion(installedVersion);
        var updating = current is not null && upper.CompareTo(current) > 0;
        var notes = new SortedDictionary<SemVersion, string>();

        void Add(SemVersion version, string markdown)
        {
            if (version.CompareTo(upper) <= 0 &&
                (updating ? version.CompareTo(current) > 0 : version.CompareTo(upper) == 0) &&
                !string.IsNullOrWhiteSpace(markdown))
                notes.TryAdd(version, markdown.Trim());
        }

        // Prefer the target's sections if multiple releases repeat the same cumulative history.
        var releases = updating
            ? detail.Versions.Where(release => new SemVersion(release.Version).CompareTo(current) > 0 &&
                new SemVersion(release.Version).CompareTo(upper) < 0).Prepend(target)
            : [target];
        foreach (var release in releases)
        {
            var sections = ReadSections(release.Changelog);
            if (sections.Count == 0)
            {
                Add(new SemVersion(release.Version), release.Changelog);
                continue;
            }

            foreach (var (version, markdown) in sections)
                Add(version, markdown);
        }
        return string.Join("\n\n", notes.Reverse().Select(note => note.Value));
    }

    private static List<(SemVersion Version, string Markdown)> ReadSections(string markdown)
    {
        var sections = new List<(SemVersion, string)>();
        using var reader = new StringReader(markdown);
        SemVersion? version = null;
        var lines = new List<string>();
        string? fence = null;
        while (reader.ReadLine() is { } line)
        {
            var marker = CodeFence.Match(line);
            if (marker.Success)
            {
                var run = marker.Groups[1].Value;
                if (fence is null)
                    fence = run;
                else if (run[0] == fence[0] && run.Length >= fence.Length &&
                    string.IsNullOrWhiteSpace(marker.Groups[2].Value))
                    fence = null;
            }
            else if (fence is null && VersionHeading.Match(line) is { Success: true } heading)
            {
                try
                {
                    var next = new SemVersion(heading.Groups["version"].Value);
                    if (version is not null)
                        sections.Add((version, string.Join('\n', lines)));
                    version = next;
                    lines.Clear();
                }
                catch (FormatException) { }
            }

            if (version is not null)
                lines.Add(line);
        }
        if (version is not null)
            sections.Add((version, string.Join('\n', lines)));
        return sections;
    }
}
