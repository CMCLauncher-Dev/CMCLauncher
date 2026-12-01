// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 服务器命令表单（CommandGenerator 的 partial 部分）：定义服务器管理命令
// （op/deop/kick/ban/ban-ip/whitelist/save-all 等）的表单定义与命令生成逻辑，
// 包含玩家名与 IPv4 地址校验。
//
// Server command forms (partial part of CommandGenerator): defines the form
// definitions and command generation logic for server administration
// commands (op/deop/kick/ban/ban-ip/whitelist/save-all, etc.), including
// player name and IPv4 address validation.
// ============================================================================

using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace CMCLauncher;

// 服务器命令表单（CommandGenerator 的 partial 部分）。
// Server command forms (partial part of CommandGenerator).
public static partial class CommandGenerator
{
    // 返回服务器管理命令的表单列表：
    // op/deop/pardon、kick/ban、ban-ip/pardon-ip、banlist、whitelist、
    // list/save-on/save-off/stop、save-all（1.14+ 支持 flush 选项）、
    // setidletimeout（1.14+）。
    // Returns the list of server administration command forms:
    // op/deop/pardon, kick/ban, ban-ip/pardon-ip, banlist, whitelist,
    // list/save-on/save-off/stop, save-all (flush option on 1.14+),
    // and setidletimeout (1.14+).
    static IEnumerable<CommandForm> ServerForms(Version version)
    {
        foreach (var command in new[] { "op", "deop", "pardon" })
            yield return new(command, $"/{command} <player>", [new("Target", "Steve")]);
        foreach (var command in new[] { "kick", "ban" })
            yield return new(
                command,
                $"/{command} <player> [reason]",
                [new("Target", "Steve"), new("Reason (optional)", "", true)]
            );
        yield return new(
            "ban-ip",
            "/ban-ip <IPv4|player> [reason]",
            [new("IPv4 address or player", "Steve"), new("Reason (optional)", "", true)]
        );
        yield return new("pardon-ip", "/pardon-ip <IPv4>", [new("IPv4 address", "192.0.2.10")]);
        yield return new(
            "banlist",
            "/banlist [players|ips]",
            [new("List type (optional)", "", true)]
        );
        yield return new(
            "whitelist",
            "/whitelist <on|off|list|reload|add|remove> [player]",
            [new("Whitelist action", "list"), new("Player (for add or remove)", "", true, EnabledForFirstField: ["add", "remove"])]
        );
        foreach (var command in new[] { "list", "save-on", "save-off", "stop" })
            yield return new(command, "/" + command, []);
        // 1.14+ 的 save-all 支持可选的 flush 参数
        // save-all on 1.14+ supports an optional flush argument
        yield return version >= Flattening
            ? new("save-all", "/save-all [flush]", [new("Save option (optional)", "", true)])
            : new("save-all", "/save-all", []);
        // setidletimeout 自 1.14 起可用
        // setidletimeout is available from 1.14 onwards
        if (version >= Flattening)
            yield return new("setidletimeout", "/setidletimeout <minutes>", [new("Minutes", "0")]);
    }

    // 根据命令名与用户填写的值生成服务器命令文本，
    // 校验玩家名（1-16 位字母/数字/下划线）与 IPv4 地址格式。
    // Generates the server command text from the command name and
    // user-entered values, validating player names (1-16 letters/digits/
    // underscores) and IPv4 address format.
    static string GenerateServer(string name, string[] values)
    {
        // 校验玩家名：1-16 位字母、数字或下划线
        // Validates a player name: 1-16 letters, digits, or underscores
        static string Player(string value) =>
            Regex.IsMatch(value, @"^[A-Za-z0-9_]{1,16}$")
                ? value
                : throw new ArgumentException("Enter a Minecraft player name.");

        // 校验 IPv4 地址：正则 + IPAddress.TryParse 双重检查
        // Validates an IPv4 address: regex + IPAddress.TryParse double check
        static bool IsIpv4(string value) =>
            Regex.IsMatch(value, @"^[0-9]{1,3}(\.[0-9]{1,3}){3}$")
            && IPAddress.TryParse(value, out var address)
            && address.AddressFamily == AddressFamily.InterNetwork;

        // 可选参数：非空时以空格前缀拼接
        // Optional argument: appended with a leading space when non-empty
        static string Optional(string value) => value.Length == 0 ? "" : " " + value;

        return name switch
        {
            "op" or "deop" or "pardon" => $"/{name} {Player(values[0])}",
            "ban" or "kick" => $"/{name} {Player(values[0])}" + Optional(values[1]),
            "ban-ip" => "/ban-ip "
                + (IsIpv4(values[0]) ? values[0] : Player(values[0]))
                + Optional(values[1]),
            "pardon-ip" => IsIpv4(values[0])
                ? "/pardon-ip " + values[0]
                : throw new ArgumentException("Enter a valid IPv4 address."),
            "banlist" when values[0] is "" or "players" or "ips" => "/banlist"
                + Optional(values[0]),
            "banlist" => throw new ArgumentException("Use players or ips for the ban list."),
            "whitelist" when values[0] is "add" or "remove" =>
                $"/whitelist {values[0]} {Player(values[1])}",
            "whitelist"
                when values[0] is "on" or "off" or "list" or "reload" && values[1].Length == 0 =>
                "/whitelist " + values[0],
            "whitelist" => throw new ArgumentException(
                "Enter a whitelist action and a player only for add or remove."
            ),
            "list" or "save-on" or "save-off" or "stop" => "/" + name,
            "save-all" when values.Length == 0 || values[0] is "" or "flush" => "/save-all"
                + Optional(values.FirstOrDefault() ?? ""),
            "save-all" => throw new ArgumentException("The only optional save argument is flush."),
            "setidletimeout" => "/setidletimeout " + Integer(values[0], 0, int.MaxValue),
            _ => throw new ArgumentException("Unsupported command."),
        };
    }
}
