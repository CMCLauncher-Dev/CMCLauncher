// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 解析适配当前游戏版本的 OptiFine 构建，运行补丁程序并生成启动配置。
// Find compatible OptiFine builds, run the patcher and assemble the launch profile.
// ============================================================================
using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CMCLauncher;

public sealed partial class LauncherCore
{
    static readonly Uri OptiFineSite = new("https://optifine.net/");
    readonly SemaphoreSlim optiFineInstallGate = new(1, 1);

    static string OptiFineBuildPattern(string gameVersion) =>
        $@"(?:preview_)?OptiFine_{Regex.Escape(gameVersion)}_HD_[A-Za-z0-9_]+";

    // 只接受指定版本的镜像条目。去重后把预览版排在稳定版之后。
    // Match the requested game version, remove duplicates and list previews after stable builds.
    internal static List<string> OptiFineBuilds(string html, string gameVersion) =>
        Regex.Matches(html, $@"href=['""]https?://optifine\.net/adloadx\?f=({OptiFineBuildPattern(gameVersion)})\.jar['""]")
            .Select(match => match.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(build => build.StartsWith("preview_", StringComparison.Ordinal))
            .ToList();

    internal static Uri OptiFineDownloadLink(string html, string build)
    {
        var link = Regex.Match(
            html,
            $@"href=['""]/?(downloadx\?f={Regex.Escape(build)}\.jar&(?:amp;)?x=[A-Za-z0-9]+)['""]"
        );
        if (!link.Success)
            throw new InvalidDataException("The OptiFine mirror did not provide a download link.");
        return new Uri(OptiFineSite, link.Groups[1].Value.Replace("&amp;", "&"));
    }

    async Task<JsonNode> OptiFineVersion(Instance instance, string storage, CancellationToken ct)
    {
        var build = instance.LoaderVersion;
        if (build == null || !Regex.IsMatch(build, $@"\A{OptiFineBuildPattern(instance.GameVersion)}\z"))
            throw new InvalidDataException("The OptiFine build does not match the Minecraft version.");

        var vanilla = await Vanilla(instance.GameVersion, storage, ct);
        var coordinate = "optifine:OptiFine:" + build;
        var library = Store.SafePath(storage, "libraries/" + Maven(coordinate));
        var metadata = Path.ChangeExtension(library, ".json");
        await optiFineInstallGate.WaitAsync(ct);
        try
        {
            var overlay = await ReadMetadata(metadata, ct);
            if (overlay == null || !File.Exists(library) ||
                overlay["libraries"].Items().Any(lib =>
                    lib.S("name").StartsWith("optifine:", StringComparison.Ordinal)
                    && !File.Exists(Store.SafePath(storage, "libraries/" + Maven(lib.S("name"))))))
            {
                overlay = await PrepareOptiFine(instance, vanilla, storage, build, coordinate, library, ct);
                await Store.AtomicJson(metadata, overlay);
            }
            return Merge(vanilla, overlay);
        }
        finally
        {
            optiFineInstallGate.Release();
        }
    }

    async Task<JsonObject> PrepareOptiFine(
        Instance instance, JsonNode vanilla, string storage, string build, string coordinate,
        string library, CancellationToken ct
    )
    {
        var java = await MatchInstanceJava(
            instance, JavaManager.RequiredMajor(instance.GameVersion, vanilla["javaVersion"].Int("majorVersion")), ct
        );
        var client = vanilla["downloads"]?["client"]
            ?? throw new InvalidDataException("The Minecraft profile has no client download.");
        var gameVersion = instance.GameVersion;
        var clientJar = Store.SafePath(storage, $"versions/{gameVersion}/{gameVersion}.jar");
        await Download(client.S("url"), clientJar, client.S("sha1"), size: client.Int("size"), ct: ct);

        Directory.CreateDirectory(Path.GetDirectoryName(library)!);
        // 将安装器、补丁输出和包装库分开暂存，避免失败时留下半成品。
        // Stage the installer, patch output and wrapper separately to keep incomplete artifacts out of the library.
        var staging = library + "." + Guid.NewGuid().ToString("N");
        var installer = staging + ".installer.jar";
        var patched = staging + ".patched.jar";
        var wrapper = staging + ".wrapper.jar";
        try
        {
            Status?.Invoke("Downloading OptiFine…");
            using var mirror = await http.GetAsync(new Uri(OptiFineSite, $"adloadx?f={build}.jar"), ct);
            mirror.EnsureSuccessStatusCode();
            var download = OptiFineDownloadLink(await mirror.Content.ReadAsStringAsync(ct), build);
            await Download(download.AbsoluteUri, installer, ct: ct);

            // 安装器未内置专用包装库时，沿用标准 LaunchWrapper 坐标。
            // Use the standard LaunchWrapper coordinate unless the installer provides its own wrapper.
            var wrapperCoordinate = "net.minecraft:launchwrapper:1.12";
            using (var archive = ZipFile.OpenRead(installer))
            {
                if (archive.GetEntry("launchwrapper-of.txt") is { } versionEntry)
                {
                    using var versionReader = new StreamReader(versionEntry.Open());
                    var version = (await versionReader.ReadToEndAsync()).Trim();
                    if (!Regex.IsMatch(version, @"\A[0-9]+(?:\.[0-9]+)+\z"))
                        throw new InvalidDataException("Invalid OptiFine LaunchWrapper version.");
                    var entry = archive.GetEntry($"launchwrapper-of-{version}.jar")
                        ?? throw new InvalidDataException("The OptiFine installer is missing LaunchWrapper.");
                    wrapperCoordinate = "optifine:launchwrapper-of:" + version;
                    entry.ExtractToFile(wrapper);
                }
                if (archive.GetEntry("optifine/Patcher.class") == null)
                    throw new InvalidDataException("The OptiFine installer is missing its patcher.");
            }

            Status?.Invoke("Installing OptiFine…");
            await RunOptiFinePatcher(java, clientJar, installer, patched, ct);
            using (var archive = ZipFile.OpenRead(patched))
                if (archive.GetEntry("optifine/OptiFineTweaker.class") == null)
                    throw new InvalidDataException("The patched OptiFine library is missing its entry point.");

            ct.ThrowIfCancellationRequested();
            if (File.Exists(wrapper))
            {
                var target = Store.SafePath(storage, "libraries/" + Maven(wrapperCoordinate));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (!File.Exists(target) || new FileInfo(target).Length == 0)
                    File.Move(wrapper, target, overwrite: true);
            }
            File.Move(patched, library, overwrite: true);

            const string tweakClass = "optifine.OptiFineTweaker";
            var overlay = new JsonObject
            {
                ["mainClass"] = "net.minecraft.launchwrapper.Launch",
                ["libraries"] = new JsonArray(
                    new JsonObject { ["name"] = wrapperCoordinate },
                    new JsonObject { ["name"] = coordinate }
                ),
            };
            if (vanilla["arguments"]?["game"] is JsonArray)
                overlay["arguments"] = new JsonObject { ["game"] = new JsonArray("--tweakClass", tweakClass) };
            else
                overlay["minecraftArguments"] = vanilla.S("minecraftArguments") + " --tweakClass " + tweakClass;
            return overlay;
        }
        finally
        {
            File.Delete(installer);
            File.Delete(patched);
            File.Delete(wrapper);
        }
    }

    async Task RunOptiFinePatcher(string java, string client, string installer, string output, CancellationToken ct)
    {
        var start = new ProcessStartInfo(java)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in new[] { "-cp", installer, "optifine.Patcher", client, installer, output })
            start.ArgumentList.Add(argument);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        using var process = Process.Start(CMCLauncher.Platform.PlatformCommand.SystemEnvironment(start))
            ?? throw new IOException("Could not start the OptiFine patcher.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            // 等待子进程退出后再清理临时文件，避免与补丁程序的写入冲突。
            // Wait for the child process to exit before cleaning up files it may still be writing.
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) when (process.HasExited) { }
            await process.WaitForExitAsync();
            ct.ThrowIfCancellationRequested();
            throw new TimeoutException("The OptiFine patcher did not finish in time.");
        }
        DebugLog?.Invoke(await stdout);
        var error = await stderr;
        if (process.ExitCode != 0 || !File.Exists(output))
            throw new IOException("The OptiFine patcher failed. " + error);
    }
}
