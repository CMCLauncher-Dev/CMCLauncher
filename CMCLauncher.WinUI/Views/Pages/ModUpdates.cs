// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（partial）：模组更新页面部分，检查并更新已安装的模组。
//
// Main  window  (partial):  the  mod  updates  page,  checking  and  updating 
// installed  mods.
// ============================================================================

using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CMCLauncher.WinUI;

public sealed partial class MainWindow
{
    internal void EnsureGameFilesIdle()
    {
        if (runningGames.Any || AnyGameLaunching)
            throw new InvalidOperationException(
                Ui("Close the game before updating mods or restoring worlds.")
            );
    }

    sealed record ModUpdate(string File, string Project, string Version, string Name,
        long Length, DateTime LastWriteTime)
    {
        public bool Matches(FileInfo file) =>
            file.Exists && file.Length == Length && file.LastWriteTimeUtc == LastWriteTime;
    }

    readonly Dictionary<string, Dictionary<string, ModUpdate>> modUpdatesByDirectory =
        new(StringComparer.OrdinalIgnoreCase);

    async Task CheckModUpdates(Instance instance, Dictionary<string, ModUpdate> updates)
    {
        EnsureGameFilesIdle();
        var gameDir = store.GameDirectory(instance);
        var foundUpdates = new Dictionary<string, ModUpdate>(StringComparer.OrdinalIgnoreCase);
        var failures = new List<string>();
        await Run(
            async ct =>
            {
                var recordsPath = Path.Combine(gameDir, ".craft-mods-native.json");
                var cfFiles = File.Exists(recordsPath)
                    ? JsonNode.Parse(await File.ReadAllTextAsync(recordsPath, ct))!.Items()
                        .Where(record => CurseForgeCommunityService.IsProject(record.S("project")))
                        .Select(record => record.S("file"))
                        .ToHashSet(StringComparer.OrdinalIgnoreCase)
                    : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var item in ContentManager.ListFiles(gameDir, "mod").Where(item => item.Enabled))
                {
                    ct.ThrowIfCancellationRequested();
                    Report(Ui("Checking mod updates") + " · " + item.File);
                    try
                    {
                        var path = ContentManager.Locate(gameDir, "mod", null, item.File);
                        var file = new FileInfo(path);
                        if (!file.Exists)
                            continue;
                        var length = file.Length;
                        var modified = file.LastWriteTimeUtc;
                        var update = cfFiles.Contains(item.File)
                            ? await curseforge.FindTrackedModUpdate(instance, item.File, ct)
                            : await modrinth.FindModUpdate(instance, path, ct);
                        if (update is { } found)
                        {
                            var candidate = new ModUpdate(
                                item.File, found.Project, found.Version, found.Name, length, modified
                            );
                            file.Refresh();
                            if (candidate.Matches(file))
                                foundUpdates[item.File] = candidate;
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        failures.Add(item.File + ": " + ex.Message);
                    }
                }
                ct.ThrowIfCancellationRequested();
                updates.Clear();
                foreach (var (file, update) in foundUpdates)
                    updates.Add(file, update);
            },
            "Checking mod updates",
            showSuccessToast: false,
            targets: WorkTargets.Files(gameDir)
        );
        if (failures.Count > 0)
        {
            foreach (var failure in failures)
                AddLog(failure);
            ShowToast(UiFormat("{0} mod update checks failed. See the log for details.", failures.Count),
                InfoBarSeverity.Warning);
        }
        else
        {
            ShowToast(foundUpdates.Count == 0
                ? Ui("No compatible updates found.")
                : UiFormat("{0} mod updates available", foundUpdates.Count));
        }
    }

    async Task ApplyModUpdates(
        Instance instance, Dictionary<string, ModUpdate> updates, IReadOnlyList<ModUpdate> requested)
    {
        if (requested.Count == 0)
            return;
        var gameDir = store.GameDirectory(instance);
        await Run(async ct =>
        {
            var failures = new List<string>();
            foreach (var update in requested)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    EnsureGameFilesIdle();
                    if (!updates.TryGetValue(update.File, out var current) || current != update)
                        continue;
                    var path = ContentManager.Locate(gameDir, "mod", null, update.File);
                    if (!update.Matches(new FileInfo(path)))
                    {
                        updates.Remove(update.File);
                        throw new IOException(Ui("The mod file changed. Check for updates again."));
                    }
                    Report(Ui("Update mod") + " · " + update.Name);
                    await modrinth.UpdateMod(
                        instance, update.File, update.Project, update.Version, ct,
                        CurseForgeCommunityService.IsProject(update.Project)
                            ? (temporary, retire, token) => curseforge.InstallContent(
                                temporary, update.Project, update.Version, "mod", null, token, retire)
                            : null
                    );
                    updates.Remove(update.File);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failures.Add(update.File + ": " + ex.Message);
                }
            }
            if (failures.Count > 0)
                throw new IOException(string.Join(Environment.NewLine, failures));
        }, "Update mod", targets: WorkTargets.Files(gameDir));
    }
}
