// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// Java  管理页面：查看、导入、扫描、下载、更新、迁移和删除本机  Java  运行时。每个已注册的  Java 
// 以卡片形式展示（版本/厂商/架构/路径），并提供  更新  /  迁移  /  移除  /  删除文件  四个图标操作。
//
// Java  management  page:  view,  import,  scan,  download,  update,  migrate, 
// and  delete  local  Java  runtimes.  Each  registered  Java  is  displayed 
// as  a  card  (version/vendor/architecture/path),  with  four  icon 
// operations:  update  /  migrate  /  remove  /  delete  files.
// ============================================================================

using CMCLauncher;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace CMCLauncher.WinUI;

/// <summary>
/// Java 管理页面：查看、导入、扫描、下载、更新、迁移和删除本机 Java 运行时。
/// 每个已登记的 Java 以卡片形式展示（版本/厂商/架构/路径），
/// 并提供"更新 / 迁移 / 移除 / 删除文件夹"四个图标操作。
/// </summary>
public sealed class JavaSettingsPage : CMCPage
{
    public JavaSettingsPage(MainWindow window)
        : base(window) { }

    /// <summary>
    /// 构建页面：顶部工具栏（导入/扫描/下载/从 PATH 导入）+ 手动 Java 路径提示 + Java 安装卡片列表。
    /// </summary>
    public override void Build()
    {
        Header(Ui("Java management"), "");
        var settings = Store.Config.Settings;
        // ---- 顶部工具栏 ----
        var toolbar = Buttons(
            // 导入 Java：通过文件选择器挑选 java.exe，检查后登记到配置
            Action(
                Ui("Import Java"),
                async (_, _) =>
                {
                    var picker = new DesktopFileOpenPicker();
                    DesktopPicker.Initialize(picker, WindowNative.GetWindowHandle(Window));
                    picker.FileTypeFilter.Add(".exe");
                    var file = await picker.PickSingleFileAsync();
                    if (file == null)
                        return;
                    await Run(
                        async ct =>
                        {
                            // 运行 java -version 等命令解析版本/厂商/架构
                            var java = await JavaManager.Inspect(file.Path, ct);
                            JavaManager.Register(settings, java);
                            await Store.Save();
                        },
                        Ui("Import Java")
                    );
                    if (PageName == "java")
                        Render();
                }
            ),
            // 扫描 Java：自动扫描系统常见安装位置
            Action(Ui("Scan Java"), async (_, _) => await ScanJava(null)),
            // 扫描文件夹：扫描用户指定的目录
            Action(
                Ui("Scan folder"),
                async (_, _) =>
                {
                    var folder = await Task.FromResult(FolderPickerNative.PickFolder(Window));
                    if (folder != null)
                        await ScanJava(folder);
                }
            ),
            // 下载 Java：弹出对话框选择版本/品牌/安装目录后下载并登记
            Action(
                Ui("Download Java"),
                async (_, _) =>
                {
                    // 主版本号选择（默认 21）
                    var versions = new BelowComboBox
                    {
                        Header = Ui("Java version"),
                        ItemsSource = new[] { 8, 11, 17, 21, 25 },
                        SelectedItem = 21,
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                    };
                    // 品牌选择（随版本联动刷新）
                    var brands = new BelowComboBox
                    {
                        Header = Ui("Java brand"),
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                    };
                    // 根据所选版本刷新可用品牌列表，并尽量保留之前的品牌选择
                    void RefreshBrands()
                    {
                        var previous = (brands.SelectedItem as JavaManager.JavaBrand)?.Id;
                        var available = JavaManager
                            .DownloadBrands((int)versions.SelectedItem)
                            .ToArray();
                        brands.ItemsSource = available;
                        brands.SelectedItem =
                            available.FirstOrDefault(brand => brand.Id == previous) ?? available[0];
                    }
                    RefreshBrands();
                    versions.SelectionChanged += (_, _) =>
                    {
                        if (versions.SelectedItem is int)
                            RefreshBrands();
                    };
                    // 安装目录：默认为启动器根目录下的 runtimes 文件夹
                    string? installParent = null;
                    var directory = new TextBlock
                    {
                        Text = Path.Combine(Store.Root, "runtimes"),
                        TextWrapping = TextWrapping.Wrap,
                    };
                    var chooseDirectory = Action(
                        Ui("Choose folder"),
                        (_, _) =>
                        {
                            var folder = FolderPickerNative.PickFolder(Window);
                            if (folder != null)
                            {
                                installParent = folder;
                                directory.Text = folder;
                            }
                        }
                    );
                    var dialog = new ContentDialog
                    {
                        XamlRoot = PageBody.XamlRoot,
                        RequestedTheme = LightTheme ? ElementTheme.Light : ElementTheme.Dark,
                        Title = Ui("Download Java"),
                        Content = new StackPanel
                        {
                            Spacing = 12,
                            Children = { versions, brands, chooseDirectory, directory },
                        },
                        PrimaryButtonText = Ui("Download Java"),
                        CloseButtonText = Ui("Cancel"),
                    };
                    if (await dialog.ShowAsync() != ContentDialogResult.Primary)
                        return;
                    var major = (int)versions.SelectedItem;
                    var brand = ((JavaManager.JavaBrand)brands.SelectedItem).Id;
                    await Run(
                        async ct =>
                        {
                            // 下载过程中通过回调更新任务阶段与日志
                            var java = await JavaManager.Download(
                                Core,
                                Store,
                                major,
                                ct,
                                message =>
                                {
                                    if (Window.activeWork != null)
                                    {
                                        Window.activeWork.Stage = message;
                                        Window.activeWork.Progress = null;
                                        Window.RefreshTaskMetrics();
                                    }
                                    AddLog(message);
                                },
                                brand,
                                installParent
                            );
                            JavaManager.Register(settings, java);
                            await Store.Save();
                        },
                        UiFormat("Download Java {0}", major)
                    );
                    if (PageName == "java")
                        Render();
                },
                true
            ),
            // 从 PATH 导入：遍历环境变量 PATH 中所有存在的 java.exe 并登记
            Action(
                Ui("Use Java from PATH"),
                async (_, _) =>
                {
                    var found = await Task.Run(() =>
                        (Environment.GetEnvironmentVariable("PATH") ?? "")
                            .Split(';')
                            .Where(s => s.Length > 0)
                            .Select(s => Path.Combine(s.Trim().Trim('"'), "java.exe"))
                            .Where(File.Exists)
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .ToList()
                    );
                    if (found.Count == 0)
                        throw new Exception(Ui("Java not found in PATH."));
                    await Run(
                        async ct =>
                        {
                            foreach (var path in found)
                            {
                                ct.ThrowIfCancellationRequested();
                                try
                                {
                                    JavaManager.Register(
                                        settings,
                                        await JavaManager.Inspect(path, ct)
                                    );
                                }
                                catch (Exception ex)
                                {
                                    // 单个条目解析失败不中断整体导入，仅记录日志
                                    AddLog(UiFormat("Skipped {0}: {1}", path, ex.Message));
                                }
                            }
                            await Store.Save();
                        },
                        Ui("Import Java from PATH")
                    );
                    Render();
                }
            )
        );
        PageBody.Children.Add(toolbar);
        // 手动设置的 Java 路径若不在已登记列表中，给出提示（建议导入以获取完整信息）
        if (
            !string.IsNullOrWhiteSpace(settings.JavaPath)
            && !settings.JavaInstallations.Any(j =>
                string.Equals(j.Path, settings.JavaPath, StringComparison.OrdinalIgnoreCase)
            )
        )
            PageBody.Children.Add(
                Text(
                    UiFormat(
                        "Manual Java setting: {0} (import it for full details)",
                        settings.JavaPath
                    ),
                    12
                )
            );
        // 空列表提示
        if (settings.JavaInstallations.Count == 0)
            PageBody.Children.Add(
                Text(Ui("No Java added yet. Import or scan local installations."), 13)
            );
        // ---- Java 安装卡片列表（按主版本号降序、厂商升序排列）----
        foreach (
            var java in settings
                .JavaInstallations.OrderByDescending(j => j.Major)
                .ThenBy(j => j.Vendor)
        )
        {
            var panel = new StackPanel { Spacing = 5 };
            panel.Children.Add(Text($"Java {java.Version} · {java.Vendor}", 14, true));
            panel.Children.Add(Text(java.Architecture + " · " + java.Path, 12));
            // Java4Shell 漏洞（CVE-2026-114938）警告：受影响的版本会显示醒目提示
            if (JavaManager.AffectedByJava4Shell(java))
            {
                var warning = Text(
                    "This Java version is affected by the Java4Shell vulnerability (CVE-2026-114938). Update to a fixed release or the launcher will disable its fast Base64 path automatically.",
                    12
                );
                warning.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                    LightTheme
                        ? Windows.UI.Color.FromArgb(255, 139, 23, 31)
                        : Windows.UI.Color.FromArgb(255, 255, 180, 188)
                );
                warning.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                panel.Children.Add(
                    new Border
                    {
                        Padding = new Thickness(10, 6, 10, 6),
                        CornerRadius = new CornerRadius(4),
                        Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                            LightTheme
                                ? Windows.UI.Color.FromArgb(255, 255, 235, 237)
                                : Windows.UI.Color.FromArgb(255, 64, 24, 32)
                        ),
                        Child = warning,
                    }
                );
            }
            // 文件已不存在的提示
            if (!File.Exists(java.Path))
                panel.Children.Add(
                    Text(Ui("File does not exist. Re-import or remove the entry."), 12)
                );
            // 移除：仅从列表删除登记，不删除本地文件（需确认弹层）
            var remove = Action(
                Ui("Remove from list"),
                async (sender, _) =>
                {
                    if (
                        !await Window.ConfirmPop(
                            (FrameworkElement)sender,
                            Ui("Remove Java entry?"),
                            java.Path,
                            Ui("Remove")
                        )
                    )
                        return;
                    JavaManager.Remove(settings, java);
                    await Store.Save();
                    Window.ShowToast(Ui("Java entry removed"));
                    Render();
                }
            );
            // 更新：检查并安装同品牌的新版本
            var update = Action(Ui("Update Java"), async (_, _) => await UpdateJava(java));
            // 迁移：将 Java 安装目录移动到用户选择的新位置
            var migrate = Action(
                Ui("Move Java"),
                async (_, _) =>
                {
                    Window.EnsureGameFilesIdle();
                    var parent = FolderPickerNative.PickFolder(Window);
                    if (parent == null)
                        return;
                    await Run(
                        async ct =>
                        {
                            Window.EnsureGameFilesIdle();
                            var removedSource = await JavaManager.MigrateJava(
                                Store,
                                java,
                                parent,
                                ct
                            );
                            Window.ShowToast(
                                Ui(
                                    removedSource
                                        ? "Java moved successfully."
                                        : "Switched to the new Java folder. Original files were kept."
                                )
                            );
                        },
                        Ui("Move Java")
                    );
                    if (PageName == "java")
                        Render();
                }
            );
            // 删除：将整个 Java 安装目录移入回收站
            var delete = Action(Ui("Delete Java folder"), async (_, _) => await DeleteJava(java));
            // 四个操作按钮统一改为图标样式（悬停显示文字提示）
            SetJavaActionIcon(update, "\uE72C");
            SetJavaActionIcon(migrate, "\uEA2A");
            SetJavaActionIcon(remove, "\uE738");
            SetJavaActionIcon(delete, "\uE74D");
            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { update, migrate, remove, delete },
            };
            var row = new Grid
            {
                ColumnSpacing = 12,
                ColumnDefinitions =
                {
                    new(),
                    new() { Width = GridLength.Auto },
                },
                Children = { panel, actions },
            };
            Grid.SetColumn(actions, 1);
            PageBody.Children.Add(CompactCard(row));
        }
    }

    /// <summary>
    /// 将操作按钮改为紧凑图标样式：16x16 图标、28x28 最小尺寸、透明背景，
    /// 原文字保留为 ToolTip 和 Automation 名称（保证可访问性）。
    /// </summary>
    static void SetJavaActionIcon(Button button, string glyph)
    {
        var label = button.Content?.ToString() ?? "";
        button.Content = new Viewbox
        {
            Width = 16,
            Height = 16,
            Child = new FontIcon { Glyph = glyph },
        };
        button.MinWidth = 28;
        button.MinHeight = 28;
        button.Padding = new Thickness(6);
        button.BorderThickness = new Thickness(0);
        button.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(
            Microsoft.UI.Colors.Transparent
        );
        ToolTipService.SetToolTip(button, label);
        AutomationProperties.SetName(button, label);
    }

    /// <summary>
    /// 删除 Java 安装目录：弹出确认对话框（默认为"取消"），
    /// 确认后二次校验目录未变化，再移入回收站并从配置中移除。
    /// </summary>
    async Task DeleteJava(JavaInstallation java)
    {
        Window.EnsureGameFilesIdle();
        var directory = JavaManager.JavaDirectoryForDeletion(Store, java);
        var dialog = new ContentDialog
        {
            XamlRoot = PageBody.XamlRoot,
            RequestedTheme = LightTheme ? ElementTheme.Light : ElementTheme.Dark,
            Title = Ui("Delete Java folder"),
            Content = Text(
                Ui(
                    "Move this Java installation to the Recycle Bin? Other apps using it may stop working."
                )
                    + Environment.NewLine
                    + directory,
                13
            ),
            PrimaryButtonText = Ui("Delete Java folder"),
            CloseButtonText = Ui("Cancel"),
            // 安全默认：按 Esc/回车触发"取消"而非"删除"
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;
        await Run(
            async ct =>
            {
                Window.EnsureGameFilesIdle();
                // 二次校验：防止确认期间目录被其他操作修改
                if (
                    !string.Equals(
                        directory,
                        JavaManager.JavaDirectoryForDeletion(Store, java),
                        StringComparison.OrdinalIgnoreCase
                    )
                )
                    throw new IOException("The Java installation folder changed.");
                ct.ThrowIfCancellationRequested();
                // 移入回收站（可恢复），仅弹出错误对话框
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(
                    directory,
                    Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                    Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin
                );
                if (Directory.Exists(directory))
                    throw new IOException("The Java installation folder was not deleted.");
                JavaManager.Remove(Store.Config.Settings, java);
                await Store.Save();
                Window.ShowToast(Ui("Java folder deleted."));
            },
            Ui("Delete Java folder")
        );
        if (PageName == "java")
            Render();
    }

    /// <summary>
    /// 更新 Java：先检查该品牌/版本/架构是否支持自动更新；
    /// 若为外部导入（非启动器管理）的安装，先提示"将单独安装新版本并切换条目，原文件保留"。
    /// </summary>
    async Task UpdateJava(JavaInstallation selected)
    {
        if (JavaManager.UpdateBrand(Store, selected) == null)
        {
            Window.ShowToast(
                Ui(
                    "Automatic updates are unavailable for this Java brand, version or architecture."
                )
            );
            return;
        }
        if (JavaManager.ManagedBrand(Store, selected) == null)
        {
            var dialog = new ContentDialog
            {
                XamlRoot = PageBody.XamlRoot,
                RequestedTheme = LightTheme ? ElementTheme.Light : ElementTheme.Dark,
                Title = Ui("Update Java"),
                Content = Text(
                    "CMCLauncher will install the update separately and switch its Java entry. The imported files will be kept.",
                    13
                ),
                PrimaryButtonText = Ui("Update Java"),
                CloseButtonText = Ui("Cancel"),
                DefaultButton = ContentDialogButton.Close,
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
                return;
        }
        await Run(
            async ct =>
            {
                Window.EnsureGameFilesIdle();
                var updated = await JavaManager.UpdateJava(Core, Store, selected, ct, AddLog);
                Window.ShowToast(Ui(updated ? "Java updated" : "No newer Java release found"));
            },
            Ui("Update Java")
        );
        if (PageName == "java")
            Render();
    }

    /// <summary>
    /// 扫描 Java：<paramref name="folder"/> 为 null 时扫描系统默认位置，否则扫描指定目录。
    /// 逐个检查候选 java.exe，跳过已忽略路径，解析失败仅记录日志不中断。
    /// </summary>
    async Task ScanJava(string? folder)
    {
        var settings = Store.Config.Settings;
        int added = 0;
        await Run(
            async ct =>
            {
                var candidates = await Task.Run(
                    () => JavaManager.Candidates(Store, folder, ct).ToList(),
                    ct
                );
                for (int index = 0; index < candidates.Count; index++)
                {
                    ct.ThrowIfCancellationRequested();
                    var path = candidates[index];
                    // 更新任务进度（"识别中 x/y"）
                    if (Window.activeWork != null)
                    {
                        Window.activeWork.Stage = UiFormat(
                            "Identifying Java {0}/{1}",
                            index + 1,
                            candidates.Count
                        );
                        Window.activeWork.Progress = 100.0 * index / candidates.Count;
                        Window.RefreshTaskMetrics();
                    }
                    // 跳过用户之前忽略的路径
                    if (settings.IgnoredJavaPaths.Contains(path, StringComparer.OrdinalIgnoreCase))
                        continue;
                    try
                    {
                        var java = await JavaManager.Inspect(path, ct);
                        JavaManager.Register(settings, java);
                        added++;
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        // 单个候选解析失败不中断扫描
                        AddLog(UiFormat("Java scan skipped {0}: {1}", path, ex.Message));
                    }
                }
                await Store.Save();
                AddLog(UiFormat("Scan finished, detected {0} Java installation(s).", added));
            },
            Ui("Scan Java")
        );
        if (PageName == "java")
            Render();
    }
}