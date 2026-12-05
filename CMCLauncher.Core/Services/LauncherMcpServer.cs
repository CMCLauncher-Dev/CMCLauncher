using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CMCLauncher;

/// <summary>Exposes the running launcher's local control interface over MCP stdio.</summary>
public static class LauncherMcpServer
{
    public const string Command = "--mcp";

    private const string ProtocolVersion = "2025-11-25";
    private const string Focus = "focus_launcher";
    private const string Launch = "request_instance_launch";
    private const string Download = "open_minecraft_download";

    private static JsonArray Tools() => new(
        Tool(Focus, "Bring CMCLauncher to the foreground."),
        Tool(Launch, "Request confirmation to start an existing Minecraft instance.",
            "instance", "The instance ID or name."),
        Tool(Download, "Open download options for a Minecraft version.",
            "version", "The Minecraft version ID, such as 1.21.1.")
    );

    public static int Run(string? profile = null)
    {
        profile ??= Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var pipe = LauncherLinkClient.PipeName(profile);
        if (!LauncherLinkClient.TryForward(LauncherLinkClient.McpPermissionCheck, pipe, 1500))
        {
            Console.Error.WriteLine("CMCLauncher MCP requires a running launcher with Allow AI agent control enabled.");
            return 1;
        }

        using var input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        Serve(input, output, url => LauncherLinkClient.TryForward(
            LauncherLinkClient.AiAgentPrefix + url, pipe, 1500));
        return 0;
    }

    internal static void Serve(TextReader input, TextWriter output, Func<string, bool> forward)
    {
        while (input.ReadLine() is { } line)
        {
            if (ProcessMessage(line, forward) is { } response)
                output.WriteLine(response);
        }
    }

    internal static string? ProcessMessage(string message, Func<string, bool> forward)
    {
        try
        {
            using var document = JsonDocument.Parse(message);
            return Handle(document.RootElement, forward)?.ToJsonString();
        }
        catch (JsonException)
        {
            return Error(null, -32700, "Parse error").ToJsonString();
        }
    }

    private static JsonObject? Handle(JsonElement message, Func<string, bool> forward)
    {
        var id = Property(message, "id");
        var method = StringProperty(message, "method");
        if (StringProperty(message, "jsonrpc") != "2.0" || method is null ||
            id.ValueKind is not (JsonValueKind.String or JsonValueKind.Number or JsonValueKind.Undefined))
            return Error(null, -32600, "Invalid Request");
        if (id.ValueKind == JsonValueKind.Undefined)
            return null;

        var parameters = Property(message, "params");
        JsonObject result;
        switch (method)
        {
            case "initialize":
                var requestedVersion = StringProperty(parameters, "protocolVersion");
                result = new()
                {
                    ["protocolVersion"] = requestedVersion is "2024-11-05" or "2025-03-26" or "2025-06-18"
                        ? requestedVersion : ProtocolVersion,
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                    ["serverInfo"] = new JsonObject { ["name"] = "cmclauncher", ["version"] = "1.0.0" },
                };
                break;
            case "ping":
                result = new();
                break;
            case "tools/list":
                result = new() { ["tools"] = Tools() };
                break;
            case "tools/call":
                var name = StringProperty(parameters, "name");
                var arguments = Property(parameters, "arguments");
                if (name is not (Focus or Launch or Download))
                    return Error(id, -32602, "Unknown tool");
                if (arguments.ValueKind is not (JsonValueKind.Object or JsonValueKind.Undefined))
                    return Error(id, -32602, "Tool arguments must be an object");
                var url = name switch
                {
                    Focus => "cmclauncher://",
                    Launch => TargetUrl("launch", StringProperty(arguments, "instance")),
                    _ => TargetUrl("download", StringProperty(arguments, "version")),
                };
                if (url is null)
                    return Error(id, -32602, "A valid instance or version is required");
                var accepted = forward(url);
                var content = new JsonObject
                {
                    ["type"] = "text",
                    ["text"] = accepted ? "The running launcher accepted the request."
                        : "The launcher could not accept the request. Open CMCLauncher and enable Allow AI agent control in Settings.",
                };
                result = new() { ["content"] = new JsonArray(content), ["isError"] = !accepted };
                break;
            default:
                return Error(id, -32601, "Method not found");
        }
        return Response(id, "result", result);
    }

    private static string? TargetUrl(string action, string? target)
    {
        if (string.IsNullOrWhiteSpace(target) || target.Length > 200 || target is "." or ".." ||
            target.Any(character => char.IsControl(character) || character is '/' or '\\' or '?' or '#' or '"'))
            return null;
        return $"cmclauncher://{action}/{Uri.EscapeDataString(target)}";
    }

    private static JsonElement Property(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;

    private static string? StringProperty(JsonElement element, string name) =>
        Property(element, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static JsonObject Error(JsonElement? id, int code, string message) =>
        Response(id, "error", new JsonObject { ["code"] = code, ["message"] = message });

    private static JsonObject Response(JsonElement? id, string kind, JsonObject payload) =>
        new() { ["jsonrpc"] = "2.0", ["id"] = id is { } value ? JsonNode.Parse(value.GetRawText()) : null,
            [kind] = payload };

    private static JsonObject Tool(string name, string description, string? argument = null, string? label = null) =>
        new()
        {
            ["name"] = name,
            ["description"] = description,
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = argument is null ? new JsonObject() :
                    new JsonObject { [argument] = new JsonObject { ["type"] = "string", ["description"] = label } },
                ["required"] = argument is null ? new JsonArray() : new JsonArray(JsonValue.Create(argument)),
                ["additionalProperties"] = false,
            },
        };
}
