// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 启动器链接测试：验证 cmclauncher:// URL 的解析（启动/下载/OAuth 回调）、
// 非法输入拒绝、实例解析歧义检测，以及主/次实例间的管道转发与本地构建
// 窗口替换行为。
//
// Launcher link tests: verifies parsing of cmclauncher:// URLs (launch /
// download / OAuth callback), rejection of malformed input, instance
// resolution ambiguity detection, and pipe forwarding plus local-build
// window replacement behavior between primary/secondary instances.
// ============================================================================

using CMCLauncher;

internal static class LauncherLinkTests
{
    public static async Task RunAsync(string profile, Action<bool, string> check)
    {
        const string launch = "cmclauncher://launch/%E6%B5%8B%E8%AF%95%20Fabric";
        const string callback = "cmclauncher://oauth/platform-name/callback?code=sample&state=fixture";
        check(LauncherLink.TryParse(launch, out var instance) &&
            instance is { Action: LauncherLinkAction.Launch, Target: "测试 Fabric" } &&
            LauncherLink.TryParse("cmclauncher://download/1.21.1", out var download) &&
            download is { Action: LauncherLinkAction.Download, Target: "1.21.1" } &&
            LauncherLink.TryParse(callback, out var oauth) &&
            oauth is { Action: LauncherLinkAction.OAuthCallback, Target: "platform-name" } &&
            oauth.Callback?.OriginalString == callback,
            "Launcher URL routes decode names and preserve OAuth callback parameters");

        string[] invalid = [
            "https://launch/1.21.1", "cmclauncher://launch/a/b", "cmclauncher://launch/%2e%2e",
            "cmclauncher://launch/a%2fb", "cmclauncher://launch/a%5cb", "cmclauncher://download/",
            "cmclauncher://download/1.21.1?source=elsewhere", "cmclauncher://download/%ZZ",
            "cmclauncher://oauth/platform-name/callback#secret", "cmclauncher://oauth/platform-name/login",
            "cmclauncher://launch/x%00", "cmclauncher://launch@evil/1.21.1",
        ];
        check(invalid.All(url => !LauncherLink.TryParse(url, out _)), "Launcher URL routes reject malformed input");

        Instance[] instances = [
            new() { Name = "Vanilla", GameVersion = "1.21.1" },
            new() { Name = "测试 Fabric", VersionId = "fabric-1.21.1", GameVersion = "1.21.1" },
        ];
        check(LauncherLink.ResolveInstances(instances, instance!.Target).Single() == instances[1] &&
            LauncherLink.ResolveInstances(instances, "fabric-1.21.1").Single() == instances[1] &&
            LauncherLink.ResolveInstances(instances, "1.21.1").Length == 2,
            "Launcher links select a named instance and detect ambiguous game versions");

        check(!LauncherLink.TryParse("cmclauncher://replace-local-window", out _),
            "External URLs cannot request a local-build replacement");
        using var localPrimary = new LauncherLinkActivation(profile + "-local", allowLocalReplacement: true);
        using var localSecondary = new LauncherLinkActivation(profile + "-local");
        await using var replacements = localPrimary.ReadAllAsync().GetAsyncEnumerator();
        check(localSecondary.RequestLocalReplacement() &&
            await replacements.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2)) &&
            replacements.Current.Action == LauncherLinkAction.ReplaceLocalWindow,
            "A newer test build can request graceful replacement of the older test window");

        using var primary = new LauncherLinkActivation(profile);
        using var secondary = new LauncherLinkActivation(profile);
        check(!secondary.RequestLocalReplacement(), "A regular launcher rejects local-build replacement");
        var foregroundHookCalled = false;
        check(primary.IsPrimary && !secondary.IsPrimary &&
            secondary.TryForward(launch, pipe => foregroundHookCalled = !pipe.IsInvalid) && foregroundHookCalled,
            "A secondary launcher forwards a URL to the existing profile");
        await using var links = primary.ReadAllAsync().GetAsyncEnumerator();
        check(await links.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2)) &&
            links.Current == instance,
            "The existing launcher receives the forwarded URL");
        check(LauncherLinkClient.TryForward("cmclauncher://", LauncherLinkClient.PipeName(profile), 1500) &&
            await links.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2)) &&
            links.Current.Action == LauncherLinkAction.Focus,
            "The lightweight entry point can focus the existing launcher without opening a second window");
    }
}
