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
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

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

        // 浏览器可请求安装，但该动作不在代理可用的协议列表内。
        // Browsers can request installation, but the agent route allowlist excludes it.
        check(LauncherLink.TryParse("cmclauncher://plugin/install/nbt-editor-winui", out var plugin) &&
            plugin is { Action: LauncherLinkAction.InstallPlugin, Target: "nbt-editor-winui" } &&
            !LauncherLink.TryParseAiAgentLink("cmclauncher://plugin/install/test", out _), "Plugin installation URL");
        string[] invalid = [
            "cmclauncher://plugin/install/Bad", "cmclauncher://plugin/install/x-",
            "cmclauncher://plugin/install/" + new string('x', 201),
            "cmclauncher://plugin/install/", "cmclauncher://plugin/install/../evil",
            "cmclauncher://plugin/install/x?url=evil", "cmclauncher://plugin/install/x%2fy",
            "cmclauncher://plugin/install/x#y", "cmclauncher://plugin/install/x--y",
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

        const string install = "cmclauncher://plugin/install/nbt-editor-winui";
        const string otherInstall = "cmclauncher://plugin/install/other";
        check(secondary.TryForward(install) && !primary.Enqueue(otherInstall)
            && await links.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2))
            && links.Current == plugin && !secondary.TryForward(install),
            "Queued and active installation prompts reject additional requests across plugin IDs");
        check(primary.Enqueue(launch)
            && await links.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2))
            && links.Current == instance && !primary.Enqueue(otherInstall),
            "Installation cooldown preserves normal links and blocks immediate retries");

        // 独立节流域：短冷却（基础 100ms、至多 3 级退避=800ms）在秒级内验证
        // 指数退避与消费复位，避免真实 3 秒冷却拖慢测试。
        using var gated = new LauncherLinkActivation(
            profile + "-gate",
            allowLocalReplacement: false,
            installCooldownMs: 100,
            maxInstallBackoffShifts: 3,
            installQuietDecayMs: 400);
        await using var gatedLinks = gated.ReadAllAsync().GetAsyncEnumerator();
        check(gated.Enqueue(install) && !gated.Enqueue(otherInstall)
            && await gatedLinks.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2))
            && gatedLinks.Current == plugin,
            "Pending installation prompts reject a concurrent request across plugin IDs");

        // 消费者推进枚举器即表示处理完确认框：异步迭代器的 finally 此刻释放单飞
        // 门闩，冷却回到基础窗口。正常链接在安装确认期间始终不受节流影响。
        // Advancing the enumerator models finishing the prompt: the async iterator's
        // finally releases the single-flight gate here and the cooldown returns to the
        // base window. Normal links are never throttled while a prompt is in flight.
        check(gated.Enqueue(launch)
            && await gatedLinks.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2))
            && gatedLinks.Current == instance,
            "The install throttle never affects normal links, even while an install prompt is pending");

        check(!gated.Enqueue(otherInstall) && !gated.Enqueue(install),
            "Both immediate retries are rejected while the base window is still closed");
        await Task.Delay(150);
        check(!gated.Enqueue(otherInstall),
            "A rejected attempt doubles the window from that moment, so the block outlasts the base cooldown");
        await Task.Delay(300);
        check(!gated.Enqueue(install),
            "Each further attempt slides the extended window from now, so the block keeps outlasting its base");
        await Task.Delay(900);
        check(gated.Enqueue(install)
            && await gatedLinks.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2))
            && gatedLinks.Current == plugin,
            "Install links recover after a quiet period longer than the capped backoff window");

        // 静默衰减：攻击暂停超过阈值后退避计数减半回落，合法用户不被残留的
        // 高位窗口长期拖累（基础 100ms、至多 3 级退避、静默阈值 200ms）。
        // Decay: when the quiet period exceeds the threshold, the backoff counter
        // halves so a stale elevated window cannot hold legitimate installs back.
        using var decay = new LauncherLinkActivation(
            profile + "-decay",
            allowLocalReplacement: false,
            installCooldownMs: 100,
            maxInstallBackoffShifts: 3,
            installQuietDecayMs: 200);
        await using var decayLinks = decay.ReadAllAsync().GetAsyncEnumerator();
        check(decay.Enqueue(install)
            && await decayLinks.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2))
            && decayLinks.Current == plugin,
            "Decay baseline: the first install prompt is accepted and consumed");
        check(decay.Enqueue(launch)
            && await decayLinks.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2))
            && decayLinks.Current == instance,
            "Decay baseline closes the prompt, releasing the single-flight gate");
        check(!decay.Enqueue(install) && !decay.Enqueue(install) && !decay.Enqueue(install),
            "Decay ramp: sustained retries escalate to the capped backoff window");
        await Task.Delay(300);
        check(!decay.Enqueue(install),
            "Decay halves the backoff after a quiet period, shrinking the elevated window");
        await Task.Delay(500);
        check(decay.Enqueue(install) &&
            await decayLinks.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2))
            && decayLinks.Current == plugin,
            "The decayed window expires sooner than the un-decayed cap, so the install entry recovers faster");

        var settings = new Settings();
        primary.SetAiAgentPermission(() => settings.AllowAiAgentControl);
        check(!secondary.TryForward(LauncherLinkClient.McpPermissionCheck),
            "The launcher refuses to start an MCP server by default");
        const string agentPrefix = "ai-agent ";
        check(!secondary.TryForward(agentPrefix + launch), "Agent commands are disabled by default");
        settings.AllowAiAgentControl = true;
        check(secondary.TryForward(LauncherLinkClient.McpPermissionCheck),
            "MCP startup is permitted when the control switch is enabled");
        check(!secondary.TryForward(agentPrefix + callback) &&
            !LauncherLink.TryParse("cmclauncher://ai-agent/launch", out _),
            "Agent commands cannot forward OAuth callbacks or be invoked through a browser URL");
        check(secondary.TryForward(agentPrefix + launch) &&
            await links.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2)) &&
            links.Current is { FromAiAgent: true, Action: LauncherLinkAction.Launch, Target: "测试 Fabric" },
            "Enabled agent commands reach the launcher with their origin marked");
        settings.AllowAiAgentControl = false;
        check(!secondary.TryForward(LauncherLinkClient.McpPermissionCheck),
            "Revoking control prevents new MCP servers from starting");
        check(!secondary.TryForward(agentPrefix + launch) && secondary.TryForward(launch),
            "Disabling agent control immediately blocks agent commands while regular links still work");
        check(await links.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2)) && !links.Current.FromAiAgent,
            "Regular launcher links retain their original dispatch path");

        // 连续转发必须全部成功：复用 server 实例时，任何一次连接都不能因为监听器
        // 重建竞态而失败。
        // Burst forwarding must succeed every time: no connection may be dropped while
        // the listener continues to reuse its server instance.
        var burst = true;
        for (var i = 0; i < 20; i++)
        {
            if (!secondary.TryForward(launch))
            {
                burst = false;
                break;
            }
            if (!await links.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2)) ||
                links.Current != instance)
            {
                burst = false;
                break;
            }
        }
        check(burst, "Twenty consecutive forwards complete without listener teardown races");

        const string call = """
            {"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"request_instance_launch","arguments":{"instance":"测试 Fabric"}}}
            """;
        using var input = new StringReader("""
            {"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25"}}
            {"jsonrpc":"2.0","method":"notifications/initialized"}
            {"jsonrpc":"2.0","id":2,"method":"tools/list"}
            """ + "\n" + call + "\n" + call.Replace("\"id\":3", "\"id\":4", StringComparison.Ordinal));
        using var output = new StringWriter();
        var calls = 0;
        LauncherMcpServer.Serve(input, output, url =>
        {
            settings.AllowAiAgentControl = ++calls == 1;
            return secondary.TryForward(agentPrefix + url);
        });
        var replies = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonNode.Parse(line)!).ToArray();
        check(replies.Length == 4 &&
            replies[0]["result"]?["protocolVersion"]?.GetValue<string>() == "2025-11-25" &&
            replies[1]["result"]?["tools"]?.AsArray().Count == 21 &&
            replies[2]["result"]?["isError"]?.GetValue<bool>() == false &&
            replies[3]["result"]?["isError"]?.GetValue<bool>() == true &&
            await links.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2)) &&
            links.Current is { FromAiAgent: true, Target: "测试 Fabric" },
            "MCP discovers tools and dispatches typed requests only while the live launcher switch is enabled");

        check(!secondary.TryForward(agentPrefix + "open_home") &&
            !secondary.TryForward(agentPrefix + "request_instance_selection Test"),
            "Revocation blocks navigation and selection");
        settings.AllowAiAgentControl = true;
        var catalog = replies[1]["result"]!["tools"]!.AsArray();
        foreach (var tool in catalog)
        {
            var name = tool!["name"]!.ToString();
            object args = name switch
            {
                "request_instance_launch" or "request_instance_selection" => new { instance = "测试 Fabric" },
                "open_minecraft_download" => new { version = "1.21.1" },
                _ => new { },
            };
            var request = System.Text.Json.JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0", id = 5, method = "tools/call", @params = new { name, arguments = args },
            });
            var reply = LauncherMcpServer.ProcessMessage(request, value => secondary.TryForward(agentPrefix + value));
            var expected = name switch
            {
                "request_instance_launch" => LauncherLinkAction.Launch,
                "request_instance_selection" => LauncherLinkAction.SelectInstance,
                "request_runtime_logs" => LauncherLinkAction.ShowLogs,
                "focus_launcher" => LauncherLinkAction.Focus,
                "open_minecraft_download" => LauncherLinkAction.Download,
                _ => LauncherLinkAction.OpenPage,
            };
            check(JsonNode.Parse(reply!)!["result"]?["isError"]?.GetValue<bool>() == false &&
                await links.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2)) &&
                links.Current.FromAiAgent && links.Current.Action == expected &&
                (expected != LauncherLinkAction.OpenPage || links.Current.Target == name) &&
                (expected != LauncherLinkAction.SelectInstance || links.Current.Target == "测试 Fabric"),
                $"MCP dispatches {name} through the gated pipe");
        }
        foreach (var action in new[] { LauncherLinkAction.SelectInstance, LauncherLinkAction.Launch, LauncherLinkAction.ShowLogs })
        {
            var agentRequest = new LauncherLink(action, "Test") { FromAiAgent = true };
            var allowed = true;
            check(!await agentRequest.ConfirmAsync(() => allowed, () => Task.FromResult(false)) &&
                await agentRequest.ConfirmAsync(() => allowed, () => Task.FromResult(true)) &&
                !await agentRequest.ConfirmAsync(() => allowed, () => { allowed = false; return Task.FromResult(true); }) &&
                !await agentRequest.ConfirmAsync(() => allowed, () => throw new Exception("Unexpected prompt")),
                $"MCP {action} requires consent and live permission before and after confirmation");
        }
        foreach (var invalidCall in new[]
        {
            """{"name":"open_settings"}""",
            """{"name":"install_plugin"}""",
            """{"name":"delete_instance"}""",
            """{"name":"open_home","arguments":{"page":"plugin:test"}}""",
            """{"name":"request_instance_selection","arguments":{"instance":"../test"}}""",
            """{"name":"request_instance_selection","arguments":{"instance":"A","instance":"B"}}""",
            """{"name":"request_runtime_logs","arguments":{"path":"test"}}""",
        })
        {
            var request = $$$"""{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{{{invalidCall}}}}""";
            var reply = LauncherMcpServer.ProcessMessage(request, _ => throw new Exception("Unexpected forward"));
            check(JsonNode.Parse(reply!)!["error"]?["code"]?.GetValue<int>() == -32602,
                $"MCP rejects {invalidCall}");
        }
        check(!secondary.TryForward(agentPrefix + install) &&
            !secondary.TryForward(agentPrefix + "open_home/../plugin") &&
            !LauncherLink.TryParse("cmclauncher://request_instance_selection/Test", out _),
            "Private MCP actions and public protocol links stay separate");
        var endpoint = primary.SetMcpEnabled(true) ?? throw new InvalidOperationException("MCP did not start");
        check(endpoint.IsLoopback && primary.SetMcpEnabled(true) == endpoint,
            "The MCP endpoint uses loopback and its address is stable while enabled");
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        using var content = new StringContent(call, Encoding.UTF8, "application/json");
        using var httpResponse = await http.PostAsync(endpoint, content);
        var httpReply = JsonNode.Parse(await httpResponse.Content.ReadAsStringAsync());
        check(httpResponse.IsSuccessStatusCode &&
            httpReply?["result"]?["isError"]?.GetValue<bool>() == false &&
            await links.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2)) &&
            links.Current is { FromAiAgent: true, Target: "测试 Fabric" },
            "The HTTP MCP endpoint invokes the same launcher tools");
        using var browserRequest = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(call, Encoding.UTF8, "application/json"),
        };
        browserRequest.Headers.Add("Origin", "https://example.com");
        using var browserResponse = await http.SendAsync(browserRequest);
        check(browserResponse.StatusCode == HttpStatusCode.Forbidden, "MCP rejects HTTP calls from browser origins");

        settings.AllowAiAgentControl = false;
        check(primary.SetMcpEnabled(false) is null && primary.McpEndpoint is null, "Disabling MCP clears the endpoint");
        try
        {
            using var stoppedResponse = await http.GetAsync(endpoint);
            check(false, "The disabled MCP endpoint must stop accepting connections immediately");
        }
        catch (HttpRequestException)
        {
            check(true, "The disabled MCP endpoint stops accepting connections immediately");
        }
    }
}