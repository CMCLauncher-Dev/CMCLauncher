// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 启动器链接（cmclauncher:// 协议）定义与解析：支持聚焦、启动实例、下载
// 版本与 OAuth 回调等动作；严格校验 URL 格式（长度、控制字符、百分号
// 转义、目标路径合法性），并提供按 Id/名称/版本解析目标实例的能力。
//
// Launcher link (cmclauncher:// protocol) definition and parsing: supports
// focus, launch instance, download version, and OAuth callback actions;
// strictly validates URL format (length, control characters, percent
// escaping, target path legality), and resolves target instances by
// Id/name/version.
// ============================================================================

using System.Text.RegularExpressions;

namespace CMCLauncher;

/// <summary>
/// 启动器链接动作类型 / Launcher link action types.
/// </summary>
public enum LauncherLinkAction
{
    /// <summary>聚焦窗口 / Focus the window.</summary>
    Focus,
    /// <summary>启动实例 / Launch an instance.</summary>
    Launch,
    /// <summary>下载版本 / Download a version.</summary>
    Download,
    /// <summary>OAuth 回调 / OAuth callback.</summary>
    OAuthCallback,
    /// <summary>替换本地构建窗口 / Replace local build window.</summary>
    ReplaceLocalWindow,
    InstallPlugin,
    OpenPage,
    ShowLogs,
    SelectInstance
}

/// <summary>
/// 启动器链接记录，包含动作、目标和可选回调 URI。
/// Launcher link record containing action, target, and optional callback URI.
/// </summary>
public sealed record LauncherLink(LauncherLinkAction Action, string Target, Uri? Callback = null)
{
    /// <summary>是否由 AI 代理发起 / Whether initiated by an AI agent.</summary>
    public bool FromAiAgent { get; init; }

    /// <summary>协议方案名 / Protocol scheme name.</summary>
    public const string Scheme = "cmclauncher";
    /// <summary>URL 最大长度 / Maximum URL length.</summary>
    public const int MaximumLength = 4096;

    // The control switch may be revoked while the local dialog is open.
    public async Task<bool> ConfirmAsync(Func<bool> controlAllowed, Func<Task<bool>> prompt)
    {
        if (Action is not (LauncherLinkAction.Launch or LauncherLinkAction.SelectInstance or LauncherLinkAction.ShowLogs))
            return false;
        if (!FromAiAgent && Action != LauncherLinkAction.Launch)
            return false;
        return (!FromAiAgent || controlAllowed()) && await prompt() && (!FromAiAgent || controlAllowed());
    }

    private static bool TryAgentAction(string message, out LauncherLink? link)
    {
        const string prefix = LauncherMcpServer.Select + " ";
        link = message switch
        {
            LauncherMcpServer.Logs => new(LauncherLinkAction.ShowLogs, ""),
            _ when LauncherMcpServer.IsPage(message) => new(LauncherLinkAction.OpenPage, message),
            _ when message.StartsWith(prefix, StringComparison.Ordinal) &&
                LauncherMcpServer.ValidTarget(message[prefix.Length..]) =>
                new(LauncherLinkAction.SelectInstance, message[prefix.Length..]),
            _ => null,
        };
        return link != null;
    }

    // MCP-only actions are deliberately unavailable to public protocol links.
    internal static bool TryParseAiAgentLink(string url, out LauncherLink? link) =>
        TryAgentAction(url, out link) ||
        TryParse(url, out link) &&
        link!.Action is LauncherLinkAction.Focus or LauncherLinkAction.Launch or LauncherLinkAction.Download;

    /// <summary>
    /// 解析 cmclauncher:// URL 为启动器链接。
    /// 严格校验：长度、前缀、控制字符、百分号转义、路由段数、目标合法性。
    /// Parses a cmclauncher:// URL into a launcher link.
    /// Strict validation: length, prefix, control characters, percent-escaping,
    /// route segment count, and target legality.
    /// </summary>
    public static bool TryParse(string input, out LauncherLink? link)
    {
        link = null;
        const string prefix = Scheme + "://";
        // 裸协议或带斜杠的裸协议视为聚焦请求
        // Bare protocol or bare protocol with slash is treated as a focus request
        if (input.Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
            input.Equals(prefix + "/", StringComparison.OrdinalIgnoreCase))
        {
            link = new(LauncherLinkAction.Focus, "");
            return true;
        }
        // 基本格式校验：长度、前缀、非法字符、URI 可解析性
        // Basic format validation: length, prefix, illegal characters, URI parseability
        if (input.Length > MaximumLength || !input.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            input.Any(character => char.IsControl(character) || character is '\\' or '#' or '"') ||
            !Uri.TryCreate(input, UriKind.Absolute, out var uri))
            return false;
        // 提取路由部分（去掉查询字符串）
        // Extract the route portion (stripping query string)
        var query = input.IndexOf('?');
        var route = (query < 0 ? input[prefix.Length..] : input[prefix.Length..query]).Split('/');
        if (route.Length is < 2 or > 3)
            return false;
        // 校验百分号转义完整性
        // Validate percent-encoding integrity
        for (var index = prefix.Length; index < input.Length; index++)
            if (input[index] == '%' && (index + 2 >= input.Length ||
                !Uri.IsHexDigit(input[index + 1]) || !Uri.IsHexDigit(input[index + 2])))
                return false;
        // 解码目标并校验合法性（禁止路径分隔符、控制字符等）
        // Decode target and validate legality (no path separators, control chars, etc.)
        var target = Uri.UnescapeDataString(route[1]);
        if (string.IsNullOrWhiteSpace(target) || target.Length > 200 || target is "." or ".." ||
            target.Any(character => char.IsControl(character) || character is '/' or '\\' or '?' or '#' or '"'))
            return false;

        // 根据路由首段分发动作类型
        // Dispatch action type based on the first route segment
        link = route[0].ToLowerInvariant() switch
        {
            "launch" when route.Length == 2 && query < 0 => new(LauncherLinkAction.Launch, target),
            "download" when route.Length == 2 && query < 0 =>
                new(LauncherLinkAction.Download, target),
            // 安装链接只接受市场 ID，不能通过查询参数指定下载源。
            // Accept only a market ID. Callers cannot supply a download source through query parameters.
            "plugin" when route.Length == 3 && route[1] == "install" && query < 0 &&
                Plugins.PluginFiles.IsValidId(route[2]) =>
                new(LauncherLinkAction.InstallPlugin, route[2]),
            "oauth" when route.Length == 3 && route[2] == "callback" &&
                Regex.IsMatch(target, @"\A[a-z0-9]+(?:-[a-z0-9]+)*\z") =>
                new(LauncherLinkAction.OAuthCallback, target, uri),
            _ => null,
        };
        return link is not null;
    }

    /// <summary>
    /// 按 Id、名称、版本 Id、游戏版本依次匹配目标实例。
    /// Resolves target instances by Id, name, version Id, and game version in order.
    /// </summary>
    public static Instance[] ResolveInstances(IEnumerable<Instance> instances, string target)
    {
        var candidates = instances.ToArray();
        // 依次尝试各匹配策略，首个有结果的策略即返回
        // Try each matching strategy in order; return on the first one with results
        foreach (var get in new Func<Instance, string?>[] { instance => instance.Id, instance => instance.Name,
            instance => instance.VersionId, instance => instance.GameVersion })
        {
            var matches = candidates.Where(instance =>
                string.Equals(get(instance), target, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length > 0)
                return matches;
        }
        return [];
    }
}
