// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（MainWindow）的部分类  ——  实例概览页面。展示单个实例的身份信息、游戏目录、版本管理选项、选项备份以及已保存的服务器列表。
//
// Partial  class  of  MainWindow  —  instance  overview  page.  Displays  a 
// single  instance's  identity  information,  game  directory,  version 
// management  options,  options  backups,  and  the  saved  servers  list.
// ============================================================================

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinRT.Interop;

namespace CMCLauncher.WinUI;

/// <summary>
/// 主窗口（MainWindow）的部分类 —— 实例概览页面。
/// 展示单个实例的身份信息、游戏目录、版本管理选项、
/// 选项备份以及已保存的服务器列表。
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>标记是否正在执行模组包（Modpack）增量更新，防止重复触发。</summary>
    bool updatingModpack;

    /// <summary>
    /// 对指定实例执行模组包（Modpack）增量更新。
    /// 通过文件选择器选取 .mrpack 或 .zip 格式的模组包文件，
    /// 经用户确认后调用 Modrinth 服务执行增量更新，
    /// 保留存档和个人游戏设置。
    /// </summary>
    /// <param name="instance">要更新的实例。</param>
    /// <param name="anchor">弹出确认框的锚点元素（通常为触发按钮）。</param>
    async Task UpdateInstanceModpack(Instance instance, FrameworkElement anchor)
    {
        // 确保游戏文件当前未被占用（游戏未在运行）
        EnsureGameFilesIdle();

        // 创建桌面文件选择器，仅允许选择 .mrpack 和 .zip 文件
        var picker = new DesktopFileOpenPicker();
        DesktopPicker.Initialize(picker, WindowNative.GetWindowHandle(this));
        picker.FileTypeFilter.Add(".mrpack");
        picker.FileTypeFilter.Add(".zip");
        var file = await picker.PickSingleFileAsync();

        // 用户未选择文件，或取消确认弹窗时直接返回
        if (file == null || !await ConfirmPop(anchor, Ui("Incremental modpack update"),
            Text(Ui("Apply the selected pack to this instance? Saves and personal game settings are kept.")),
            Ui("Incremental modpack update")))
            return;

        // 再次确认游戏文件空闲，并防止并发更新
        EnsureGameFilesIdle();
        if (updatingModpack)
            throw new InvalidOperationException(Ui("Wait for the modpack update to finish."));

        ModpackUpdateResult? result = null;
        updatingModpack = true;
        try
        {
            // 在后台线程执行模组包更新，支持取消
            await Run(async ct =>
            {
                result = await Task.Run(() => modrinth.UpdatePack(instance, file.Path, ct), ct);
            }, Ui("Incremental modpack update"), showSuccessToast: false, targets: WorkTargets.Runtime(store.GameDirectory(instance)));
        }
        finally { updatingModpack = false; }

        // 更新成功后刷新界面并报告更新结果统计
        if (result != null)
        {
            Render();
            Report(UiFormat("Modpack updated. Added {0}, replaced {1}, removed {2}, unchanged {3}.",
                result.Added, result.Replaced, result.Removed, result.Unchanged));
        }
    }

    /// <summary>
    /// 渲染实例概览页面。
    /// 将实例信息分为三个卡片区域：
    /// 1. 身份信息（名称、版本、描述、图标及编辑按钮）
    /// 2. 游戏目录（路径显示及打开文件夹按钮）
    /// 3. 版本管理（调试模式、内存优化、模组包操作、删除版本）
    /// 此外还包含选项备份卡片和已保存服务器列表。
    /// </summary>
    /// <param name="instance">要展示概览的实例。</param>
    void InstanceOverview(Instance instance)
    {
        // ===== 第一部分：身份信息卡片 =====
        var details = new StackPanel { Spacing = 6 };

        // 实例名称：最大两行，超出部分以省略号截断
        var title = Text(instance.Name, 20, true);
        title.MaxLines = 2;
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        details.Children.Add(title);

        // 显示 Minecraft 版本和加载器类型（如 Forge、Fabric 等）
        details.Children.Add(
            Text($"Minecraft {instance.GameVersion} · {LoaderCategory(instance.Loader)}", 13)
        );

        // 显示实例描述，无描述时显示占位文字
        details.Children.Add(
            Text(
                instance.Description.Length == 0 ? Ui("No description yet.") : instance.Description,
                13
            )
        );

        // 身份区域布局：左侧为 56x56 的实例图标，右侧为文字详情
        var identity = new Grid { ColumnSpacing = 14 };
        identity.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        identity.ColumnDefinitions.Add(new ColumnDefinition());
        identity.Children.Add(
            new Border
            {
                Width = 56,
                Height = 56,
                VerticalAlignment = VerticalAlignment.Top,
                Child = InstanceIcon(instance),
            }
        );
        Grid.SetColumn(details, 1);
        identity.Children.Add(details);

        // 汇总面板：身份信息 + 编辑按钮行
        var summary = new StackPanel { Spacing = 14 };
        summary.Children.Add(identity);
        summary.Children.Add(
            Buttons(
                Action(Ui("Edit name"), async (_, _) => await EditInstance("name")),
                Action(Ui("Edit description"), async (_, _) => await EditInstance("description")),
                Action(Ui("Edit icon"), async (_, _) => await EditInstance("icon"))
            )
        );
        var summaryCard = Card(summary);
        summaryCard.Tag = "instance-overview";
        PageBody.Children.Add(summaryCard);

        // ===== 第二部分：游戏目录卡片 =====
        var folder = new StackPanel { Spacing = 10 };
        folder.Children.Add(Text(Ui("Game directory"), 15, true));

        // 显示游戏目录路径，支持文本选择和自动换行
        var path = Text(store.GameDirectory(instance), 12);
        path.IsTextSelectionEnabled = true;
        path.TextWrapping = TextWrapping.Wrap;
        folder.Children.Add(path);

        // "打开文件夹"按钮，在文件资源管理器中打开该目录
        folder.Children.Add(
            Buttons(
                Action(
                    Ui("Open folder [context 293]"),
                    (_, _) => OpenFolder(store.GameDirectory(instance))
                )
            )
        );
        var folderCard = Card(folder);
        folderCard.Tag = "instance-directory";
        PageBody.Children.Add(folderCard);

        // ===== 第三部分：版本管理卡片 =====
        var management = new StackPanel { Spacing = 10 };
        management.Children.Add(Text(Ui("Version management"), 15, true));

        // 实例调试模式开关：开启后启动游戏时附加调试参数
        var debug = new ToggleSwitch
        {
            Header = Ui("Instance debug mode"),
            IsOn = instance.DebugMode,
            Tag = "instance-debug-mode",
            OnContent = Ui("context.settingspage.on"),
            OffContent = Ui("Off"),
        };
        // 切换时立即保存设置
        debug.Toggled += async (_, _) =>
        {
            instance.DebugMode = debug.IsOn;
            try { await store.Save(); }
            catch (Exception ex) { await Error(ex); }
        };
        management.Children.Add(debug);

        var actions = new FlowPanel();
        // 内存优化选项：仅在平台支持内存优化时显示
        if (LauncherPlatform.Current.SupportsMemoryOptimization)
        {
            // 三态选项：跟随启动器设置 / 开启 / 关闭
            var memoryOptimization = new ComboBox
            {
                ItemsSource = new[] { Ui("Follow launcher settings"), Ui("context.settingspage.on"), Ui("Off") },
                // 根据当前实例设置映射到对应的下拉索引
                SelectedIndex = instance.OptimizeMemoryBeforeLaunch switch { true => 1, false => 2, _ => 0 },
            };
            // 选择变化时更新实例设置并保存
            memoryOptimization.SelectionChanged += async (_, _) =>
            {
                if (memoryOptimization.SelectedIndex < 0)
                    return;
                instance.OptimizeMemoryBeforeLaunch = memoryOptimization.SelectedIndex switch
                {
                    1 => true,
                    2 => false,
                    _ => null, // null 表示"跟随启动器设置"
                };
                try { await store.Save(); }
                catch (Exception ex) { await Error(ex); }
            };
            var memoryLabel = Text("Optimize memory before launching", 13);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetLabeledBy(memoryOptimization, memoryLabel);
            management.Children.Add(memoryLabel);
            actions.Children.Add(memoryOptimization);
        }

        if (LauncherCore.CanEditInstance(instance))
            actions.Children.Add(Action("Edit instance", async (_, _) => await EditInstanceRuntime(instance)));
        actions.Children.Add(Action("Incremental modpack update",
            async (sender, _) => await UpdateInstanceModpack(instance, (FrameworkElement)sender)));
        actions.Children.Add(Action("Export modpack", (_, _) =>
        {
            page = "modpack-export";
            Render();
        }));
        actions.Children.Add(VersionDeleteButton(Action("Delete version",
            async (sender, _) => await ConfirmDeleteInstance(instance, (FrameworkElement)sender))));
        management.Children.Add(actions);
        var managementCard = Card(management);
        managementCard.Tag = "instance-management";
        PageBody.Children.Add(managementCard);

        // ===== 第四部分：选项备份卡片 =====
        PageBody.Children.Add(OptionsBackupCard(instance));

        // ===== 第五部分：已保存服务器卡片 =====
        var servers = new StackPanel { Spacing = 10 };
        servers.Children.Add(Text(Ui("Saved servers"), 15, true));

        // "显示服务器"按钮：点击后异步读取服务器列表并渲染
        servers.Children.Add(Action("Show servers", async (_, _) =>
        {
            // 在后台线程读取游戏目录中的服务器配置文件
            var list = await Task.Run(() => SavedServers.Read(store.GameDirectory(instance)));

            // 清除之前渲染的服务器条目（保留标题和按钮，即索引 0 和 1）
            while (servers.Children.Count > 2) servers.Children.RemoveAt(2);

            // 无服务器时显示占位提示
            if (list.Count == 0) servers.Children.Add(Text(Ui("No saved servers"), 13));

            // 为每个服务器创建一行：名称、地址、复制地址按钮
            foreach (var server in list)
            {
                var row = new StackPanel { Spacing = 4 };
                row.Children.Add(Text(server.Name, 14, true));
                row.Children.Add(Text(server.Address, 13));
                // 复制服务器地址到剪贴板
                row.Children.Add(Action("Copy address", (_, _) =>
                {
                    if (!DesktopClipboard.TrySetText(WinRT.Interop.WindowNative.GetWindowHandle(this), server.Address, out var error))
                        throw new IOException(error);
                }));
                servers.Children.Add(CompactCard(row));
            }
        }));
        PageBody.Children.Add(Card(servers));
    }
}