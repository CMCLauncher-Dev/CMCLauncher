using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CMCLauncher;

// 用服务端 ID 切换披风，译名仅用于展示。
// Select by service ID and keep localized labels for display only.
public sealed record PlayerCape(string Id, string Alias, string Url, bool Active)
{
    public string Label(Func<string, string> translate)
    {
        // 兼容直撇号和弯撇号，如 Follower's 和 Founder’s。
        // Normalize both apostrophe styles before matching service aliases.
        var key = Alias.Replace(" ", "").Replace("-", "").Replace("_", "")
            .Replace("'", "").Replace("’", "").ToLowerInvariant() switch
        {
            "mapmaker" => "Realms Mapmaker Cape",
            "moderator" => "Mojira Moderator Cape",
            "translatorchinese" => "Crowdin Chinese Translator Cape",
            "translator" => "Crowdin Translator Cape",
            "cobalt" => "Cobalt Cape",
            "crafter" => "Crafter Cape",
            "hero" => "Hero Cape",
            "twisted" => "Twisted Cape",
            "snowgolem" => "Snow Golem Cape",
            "moonlighttrail" => "Moonlight Trail Cape",
            "migrator" => "Migrator Cape",
            "vanilla" => "Vanilla Cape",
            "cherryblossom" => "Cherry Blossom Cape",
            "15thanniversary" or "15thyear" => "15th Anniversary Cape",
            "purpleheart" or "twitch" => "Purple Heart Cape",
            "follower" or "followers" or "tiktok" => "Follower’s Cape",
            "mcc15year" or "mcc15thyear" or "mcc" => "MCC 15th Year Cape",
            "mojang" => "Mojang Cape",
            "mojangstudios" => "Mojang Studios Cape",
            "pancape" or "pan" => "Pan Cape",
            "creeper" => "Creeper Cape",
            "founders" => "Founder’s Cape",
            "home" => "Home Cape",
            "menace" => "Menace Cape",
            "yearn" => "Yearn Cape",
            "builder" => "Builder Cape",
            "common" => "Common Cape",
            "aurora" => "Aurora Cape",
            "pounce" => "Pounce Cape",
            "avalanche" => "Avalanche Cape",
            "winterwings" => "Winter Wings Cape",
            "coldshoulder" => "Cold Shoulder Cape",
            "copper" => "Copper Cape",
            "zombiehorse" => "Zombie Horse Cape",
            "minecraftexperience" or "experience" => "Minecraft Experience Cape",
            "mojangoffice" or "office" => "Mojang Office Cape",
            "minecon2011" => "MINECON 2011 Cape",
            "minecon2012" => "MINECON 2012 Cape",
            "minecon2013" => "MINECON 2013 Cape",
            "minecon2015" => "MINECON 2015 Cape",
            "minecon2016" => "MINECON 2016 Cape",
            _ => null,
        };
        // 未收录的披风保留原名。/ Keep the original alias only for unknown capes.
        return key == null ? Alias : translate(key);
    }

    // 纹理请求不携带账号凭据。/ Never send account credentials to the texture host.
    public async Task<byte[]> Texture(CancellationToken ct)
    {
        var uri = new Uri(Url);
        if (uri.Host != "textures.minecraft.net" || !uri.IsDefaultPort || uri.UserInfo.Length != 0)
            throw new InvalidDataException();
        var data = await SkinImport.Download(new UriBuilder(uri) { Scheme = "https", Port = -1 }.Uri.AbsoluteUri, ct);
        if (data[19] != 64 || data[23] != 32)
            throw new InvalidDataException();
        return data;
    }
}

public sealed class PlayerProfile(LauncherCore core, Account account)
{
    const string Endpoint = "https://api.minecraftservices.com/minecraft/profile";

    public static bool ValidName(string name) => Regex.IsMatch(name, @"\A[A-Za-z0-9_]{3,16}\z");

    // 只有服务端接受改名后才更新本地名称，保留 UUID。
    // Keep the UUID and update the local name only after server acceptance.
    public async Task Rename(string name, CancellationToken ct)
    {
        if (!ValidName(name))
            throw new ArgumentException("Use 3–16 letters (A–Z), digits or underscores.");
        await Send(HttpMethod.Put, "/name/" + name, ct);
        account.Name = name;
    }

    public async Task<PlayerCape[]> Capes(CancellationToken ct)
    {
        var profile = await Send(HttpMethod.Get, "", ct);
        if (profile?["capes"] is not JsonArray items)
            throw new InvalidDataException("Could not load capes.");
        return items.OfType<JsonObject>().Where(c => c.S("id").Length > 0)
            .Select(c => new PlayerCape(c.S("id"), c.S("alias").Length > 0 ? c.S("alias") : c.S("id"),
                c.S("url"), c.S("state") == "ACTIVE")).ToArray();
    }

    // 空选择表示卸下披风。/ An empty selection unequips the current cape.
    public Task Equip(PlayerCape? cape, CancellationToken ct) =>
        Send(cape == null ? HttpMethod.Delete : HttpMethod.Put, "/capes/active", ct, cape);

    async Task<JsonNode?> Send(HttpMethod method, string path, CancellationToken ct, PlayerCape? cape = null)
    {
        if (!MicrosoftAuth.IsVerifiedMinecraftPlayer(account))
            throw new InvalidOperationException("Select a verified Minecraft Java account.");
        using var request = new HttpRequestMessage(method, Endpoint + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CredentialVault.Read(account).S("accessToken"));
        if (cape != null)
            request.Content = JsonContent.Create(new { capeId = cape.Id });
        using var response = await core.Http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw new IOException((int)response.StatusCode switch
            {
                401 => "Refresh account",
                429 => "Too many requests. Try again later.",
                400 or 403 or 409 when path.StartsWith("/name/") => "Name unavailable or name change on cooldown.",
                _ => $"Minecraft HTTP {(int)response.StatusCode}",
            });
        return method == HttpMethod.Get ? await response.Content.ReadFromJsonAsync<JsonNode>(cancellationToken: ct) : null;
    }
}
