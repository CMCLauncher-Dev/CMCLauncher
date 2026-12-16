// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 验证市场快照和发布者身份，并独立检查已安装文件是否发生变化。
// Verify market snapshots and publisher identity, and track installed file changes separately.
// ============================================================================
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CMCLauncher.Plugins;

internal sealed class Cpts(string directory, string anchor = Cpts.Root, string? launcherRoot = null)
{
    // 根公钥随启动器发布，不能从待验证的市场快照中获取。
    // Ship the trust anchor with the launcher so a snapshot cannot supply its own root.
    internal const string Root = "MIIBojANBgkqhkiG9w0BAQEFAAOCAY8AMIIBigKCAYEAykj+NP9r1rWY5Ji787Xinto3OWKxsyTQ3HgJNR4zA7uzLTKTL//1AVlBrOvUMJTfhOUPHPzRBYMO7W9kRRCe2NHTnl/GLhAYa2sZB0dTIm4sYTXYB6ng3Hi4yNeCJnPCR3yRxKdJAwNz+e8zyDPmUC3cNdvEGo/1e5azp0JeTXp/avXfNZOlEVJltveKRCqrNqSqT8Al5LCPpgEdFUjovp2jSy3pynw+//ZfTxLVASdj05wZPezbvCnh2bax+wa/LA1nYJHCz5cMxj4KnbERVtHy7SprurmAaGLegIlxhULxyquo6bu8JFnKysYUND4H95J7FTiwN9S+cXb9SHTumGaw9EYMnsDA46A9viOjxzS7i+Ko1Ih7jy0JZTy/ucn0+L9fDUsKJqqiiNBjJBaoUyCF6uXf5lYSNqat2GtU60NUiIJ3s2CS+d8xJARptbcApdf3tzwFrvAbMz5QULf0kXnqoSYylkhb2VW7+Ut7BM3TuubTuB/fdP50LWCGW0sbAgMBAAE=";
    internal record Envelope(string Key, string Body, string Signature);
    internal record Bundle(Envelope Keys, Envelope Publishers, Envelope Revocations, Envelope Index);
    internal record Keys(long Epoch, long Expires, Dictionary<string,string> Public);
    internal record Publisher(string Name, string Tier, string[] Keys);
    internal record Publishers(long Epoch, Dictionary<string,Publisher> Plugins);
    internal record Revocations(long Epoch, string[] Keys, string[] Publishers, string[] Plugins);
    internal record Index(long Epoch, long Sequence, Dictionary<string,string> Documents, Dictionary<string,Envelope> Packages);
    internal record Inventory(string Id, string Version, Dictionary<string,string> Files);
    private record State(Keys Keys, Publishers Publishers, Revocations Revoked, Index Index, string Floor);
    private static readonly object Gate = new();
    private volatile State? state;
    private static InvalidDataException Invalid() => new("CPTS verification failed");
    private static void Require(bool valid) { if (!valid) throw Invalid(); }

    internal static T Decode<T>(byte[] bytes) where T : class
    {
        using var doc = JsonDocument.Parse(bytes);
        Check(doc.RootElement);
        return doc.Deserialize<T>(PluginRegistry.Json) ?? throw Invalid();

        static void Check(JsonElement value)
        {
            if (value.ValueKind == JsonValueKind.Object)
            {
                // 属性名按宿主的大小写规则去重，避免同一字段出现两种解释。
                // Reject duplicate names using the host's case rules so each field has one interpretation.
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in value.EnumerateObject()) { Require(names.Add(p.Name)); Check(p.Value); }
            }
            else if (value.ValueKind == JsonValueKind.Array)
                foreach (var item in value.EnumerateArray()) Check(item);
        }
    }

    private static T Verify<T>(Envelope e, string kind, string spki) where T : class
    {
        using var rsa = RSA.Create();
        rsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(spki), out _);
        Require(e.Body.All(c => c <= 127));
        // 签名绑定用途、密钥 ID 和原始 Base64 正文，避免重新序列化改变签名字节。
        // Bind the purpose, key ID and original Base64 body without reserializing the JSON.
        var message = Encoding.ASCII.GetBytes($"CPTS1/{kind}/{PluginFiles.Id(e.Key)}/{e.Body}");
        Require(rsa.KeySize >= 3072 && Convert.ToBase64String(rsa.ExportSubjectPublicKeyInfo()) == spki &&
            rsa.VerifyData(message, Convert.FromBase64String(e.Signature), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        return Decode<T>(Convert.FromBase64String(e.Body));
    }

    internal void Accept(Bundle bundle)
    {
        try
        {
            var keys = Verify<Keys>(bundle.Keys, "keys", anchor);
            var publishers = Verify<Publishers>(bundle.Publishers, "publishers", anchor);
            var revoked = Verify<Revocations>(bundle.Revocations, "revocations", anchor);
            Require(keys.Public.Values.Distinct().Count() == keys.Public.Count && !keys.Public.ContainsValue(anchor));
            var owners = new Dictionary<string, (string, string)>();
            foreach (var publisher in publishers.Plugins.Values)
            {
                Require(publisher.Tier is "official" or "verified" or "community");
                foreach (var key in publisher.Keys)
                {
                    Require(!key.StartsWith("registry-", StringComparison.Ordinal));
                    var identity = (publisher.Name, publisher.Tier);
                    Require(owners.TryAdd(key, identity) || owners[key] == identity);
                }
            }
            // 根密钥签署授权列表，市场索引由获授权且未撤销的 Registry 密钥签署。
            // The root signs the policy lists. An authorized, active registry key signs the index.
            var signer = bundle.Index.Key;
            Require(signer.StartsWith("registry-", StringComparison.Ordinal) && !revoked.Keys.Contains(signer));
            var index = Verify<Index>(bundle.Index, "index", keys.Public[signer]);
            Require(keys.Epoch > 0 && keys.Epoch == publishers.Epoch && keys.Epoch == revoked.Epoch &&
                index.Epoch == keys.Epoch && index.Sequence > 0 && keys.Expires > DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            lock (Gate)
            {
                Directory.CreateDirectory(directory);
                var path = Path.Combine(directory, "cpts.floor");
                using var mutex = File.Open(path + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
                var fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(bundle)));
                // 固定宽度使字典序与版本顺序一致。同版本只接受摘要相同的快照。
                // Fixed widths preserve numeric order in string comparisons. Equal versions must have identical digests.
                var next = $"{keys.Epoch:D19}-{index.Sequence:D19}-{fingerprint}";
                if (File.Exists(path))
                {
                    var last = File.ReadAllText(path);
                    Require(last.Length == next.Length && (last == next || string.CompareOrdinal(next[..39], last[..39]) > 0));
                }
                File.WriteAllText(path + ".new", next);
                File.Move(path + ".new", path, true);
                state = new(keys, publishers, revoked, index, next);
            }
        }
        catch (Exception ex) when (ex is not IOException)
        { throw new InvalidDataException("CPTS verification failed", ex); }
    }

    // 其他启动器进程可能已接受更新的快照，使用缓存前需对照磁盘记录。
    // Check the persisted version before reusing a snapshot another process may have superseded.
    private State Current => state is { } s && s.Keys.Expires > DateTimeOffset.UtcNow.ToUnixTimeSeconds()
        && File.ReadAllText(Path.Combine(directory, "cpts.floor")) == s.Floor ? s : throw Invalid();

    internal void Invalidate() => state = null;

    internal bool Available => state != null;
    internal Envelope? OptionalSignature(string id) =>
        state?.Index.Packages.TryGetValue(id, out var signature) == true ? signature : null;

    internal byte[] Document(string path) => Current.Index.Documents.TryGetValue(path, out var data)
        ? Convert.FromBase64String(data) : throw new IOException("Missing signed document " + path);
    internal T Read<T>(string path) where T : class => Decode<T>(Document(path));
    internal Envelope Signature(string id) => Current.Index.Packages.TryGetValue(id, out var e) ? e : throw Invalid();
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static (Inventory Files,string Label) Authenticate(State s, Envelope e, string id, string version)
    {
        if (!s.Publishers.Plugins.TryGetValue(id, out var p) || !s.Keys.Public.ContainsKey(e.Key)) throw Invalid();
        Require(!e.Key.StartsWith("registry-", StringComparison.Ordinal) && p.Keys.Contains(e.Key) &&
            !s.Revoked.Keys.Contains(e.Key) && !s.Revoked.Publishers.Contains(p.Name) &&
            !s.Revoked.Plugins.Contains(id) && !s.Revoked.Plugins.Contains(id + "@" + version));
        var inventory = Verify<Inventory>(e, "plugin", s.Keys.Public[e.Key]);
        Require(inventory.Id == id && inventory.Version == version);
        var tier = p.Tier switch {
            "official" => "Official Plugin",
            "verified" => "Verified Publisher",
            _ => throw Invalid()
        };
        return (inventory, $"{tier} · {p.Name} · ✓ CPTS");
    }

    // 下载前只能核对清单与市场声明的摘要，安装时还要校验实际文件。
    // Before download, compare the inventory with the advertised digest. Installation checks the actual bytes.
    internal string Describe(DirectPluginInfo info, string path)
    {
        try
        {
            var (inv, label) = Authenticate(Current, Signature(info.Id), info.Id, info.Version);
            Require(inv.Files.Count == 2 && inv.Files["plugin.json"] == Hash(Document(path)) &&
                inv.Files[info.Download.Path] == info.Download.Sha256.ToLowerInvariant());
            return label;
        }
        catch { return ""; }
    }

    internal string DescribeInstalled(string directory, PluginManifest plugin)
    {
        try
        {
            string? label = null;
            CheckDirectory(directory, plugin.Id, plugin.Version, "plugin.json", verified: value => label = value);
            return label ?? "";
        }
        catch { return ""; }
    }

    // 从同一轮读取中计算文件摘要并返回目标内容，托管程序集直接使用这些字节。
    // Hash the files and return the requested bytes from the same pass for managed assembly loading.
    internal byte[] CheckDirectory(string root, string id, string version, string requested, string? pinned = null, Action<string>? verified = null, Action<string>? capture = null)
    {
        var files = new Dictionary<string,string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        byte[]? signature = null, result = null;
        long remaining = 512L << 20;
        root = Path.GetFullPath(root);
        // macOS 的 /var 等系统路径可能是链接。检查启动器根目录及其下的每一级目录。
        // System paths such as /var on macOS may be symlinks. Check the launcher root and every level below it.
        var boundary = Path.TrimEndingDirectorySeparator(Path.GetFullPath(launcherRoot ?? directory));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        for (var parent = new DirectoryInfo(root); ; parent = parent.Parent ?? throw Invalid())
        {
            Require(!parent.Attributes.HasFlag(FileAttributes.ReparsePoint));
            if (parent.FullName.Equals(boundary, comparison))
                break;
        }
        Visit(root);
        // 安装文件完整性与发布者认证独立。撤销标识不会改变已安装文件的基准摘要。
        // Installation integrity is independent of publisher certification.
        var digest = Hash(JsonSerializer.SerializeToUtf8Bytes(files.OrderBy(pair => pair.Key, StringComparer.Ordinal)));
        if (pinned != null && pinned != digest)
            throw new InvalidDataException("Installed plugin files changed");
        capture?.Invoke(digest);
        if (verified != null && signature != null)
        {
            var snapshot = Current;
            var (inventory, label) = Authenticate(snapshot, Decode<Envelope>(signature), id, version);
            Require(files.Count == inventory.Files.Count &&
                files.All(f => inventory.Files.TryGetValue(f.Key, out var h) && h == f.Value));
            Require(snapshot == Current);
            verified(label);
        }
        return result ?? throw Invalid();

        void Visit(string folder)
        {
            foreach (var path in Directory.EnumerateFileSystemEntries(folder))
            {
                var name = PluginFiles.Relative(Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/'));
                var attrs = File.GetAttributes(path);
                Require(seen.Count < 8192 && name.Length <= 1024 && seen.Add(name) && !attrs.HasFlag(FileAttributes.ReparsePoint));
                if (attrs.HasFlag(FileAttributes.Directory)) { Visit(path); continue; }
                Require((remaining -= new FileInfo(path).Length) >= 0);
                var bytes = File.ReadAllBytes(path);
                // 签名文件仅用于认证，不参与其自身所描述的内容摘要。
                // The signature is evidence for the payload and cannot be part of the payload it signs.
                if (name == "plugin.sig") signature = bytes;
                else
                {
                    files.Add(name, Hash(bytes));
                    if (name == requested) result = bytes;
                }
            }
        }
    }
}
