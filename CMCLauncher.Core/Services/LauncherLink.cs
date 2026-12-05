using System.Text.RegularExpressions;

namespace CMCLauncher;

public enum LauncherLinkAction { Focus, Launch, Download, OAuthCallback, ReplaceLocalWindow }

public sealed record LauncherLink(LauncherLinkAction Action, string Target, Uri? Callback = null)
{
    public bool FromAiAgent { get; init; }

    public const string Scheme = "cmclauncher";
    public const int MaximumLength = 4096;

    internal static bool TryParseAiAgentLink(string url, out LauncherLink? link) =>
        TryParse(url, out link) &&
        link!.Action is LauncherLinkAction.Focus or LauncherLinkAction.Launch or LauncherLinkAction.Download;

    public static bool TryParse(string input, out LauncherLink? link)
    {
        link = null;
        const string prefix = Scheme + "://";
        if (input.Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
            input.Equals(prefix + "/", StringComparison.OrdinalIgnoreCase))
        {
            link = new(LauncherLinkAction.Focus, "");
            return true;
        }
        if (input.Length > MaximumLength || !input.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            input.Any(character => char.IsControl(character) || character is '\\' or '#' or '"') ||
            !Uri.TryCreate(input, UriKind.Absolute, out var uri))
            return false;
        var query = input.IndexOf('?');
        var route = (query < 0 ? input[prefix.Length..] : input[prefix.Length..query]).Split('/');
        if (route.Length is < 2 or > 3)
            return false;
        for (var index = prefix.Length; index < input.Length; index++)
            if (input[index] == '%' && (index + 2 >= input.Length ||
                !Uri.IsHexDigit(input[index + 1]) || !Uri.IsHexDigit(input[index + 2])))
                return false;
        var target = Uri.UnescapeDataString(route[1]);
        if (string.IsNullOrWhiteSpace(target) || target.Length > 200 || target is "." or ".." ||
            target.Any(character => char.IsControl(character) || character is '/' or '\\' or '?' or '#' or '"'))
            return false;

        link = route[0].ToLowerInvariant() switch
        {
            "launch" when route.Length == 2 && query < 0 => new(LauncherLinkAction.Launch, target),
            "download" when route.Length == 2 && query < 0 =>
                new(LauncherLinkAction.Download, target),
            "oauth" when route.Length == 3 && route[2] == "callback" &&
                Regex.IsMatch(target, @"\A[a-z0-9]+(?:-[a-z0-9]+)*\z") =>
                new(LauncherLinkAction.OAuthCallback, target, uri),
            _ => null,
        };
        return link is not null;
    }

    public static Instance[] ResolveInstances(IEnumerable<Instance> instances, string target)
    {
        var candidates = instances.ToArray();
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
