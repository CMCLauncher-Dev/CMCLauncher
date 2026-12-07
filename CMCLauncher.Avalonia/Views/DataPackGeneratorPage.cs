// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（partial）：数据包生成器页面部分，用于生成自定义数据包。
//
// Main  window  (partial):  the  data  pack  generator  page,  for  generating 
// custom  data  packs.
// ============================================================================

using Avalonia.Controls;
using CMCLauncher.Core.Minecraft.DataPacks;

namespace CMCLauncher.Avalonia.Views;

/// <summary>
/// <see cref="MainWindow"/> 的部分类，实现数据包生成器页面。
/// 用户可分三步（基本信息 → 内容编辑 → 预览导出）创建自定义数据包。
/// Partial class of <see cref="MainWindow"/> implementing the data pack generator page.
/// Users create a custom data pack in three steps (basics → content editor → preview & export).
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>
    /// 数据包基本信息的草稿，跨页面重渲染持久化，
    /// 避免用户切换步骤时丢失已填写的内容。
    /// Draft of the data pack's basic information, persisted across page
    /// re-renders so the user's input is not lost when switching steps.
    /// </summary>
    DataPackOptions dataPackBasicDraft = new("", "", Namespace: "my_pack");

    /// <summary>
    /// 构建并返回数据包生成器页面的 UI 控件。
    /// 页面分为三个步骤：
    /// <list type="number">
    /// <item>基本信息（名称、命名空间、游戏版本、描述）</item>
    /// <item>内容编辑器（条目模板）</item>
    /// <item>预览与导出（生成文件列表、导出为 ZIP 或文件夹）</item>
    /// </list>
    /// Builds and returns the data pack generator page UI.
    /// The page is divided into three steps:
    /// <list type="number">
    /// <item>Basic information (name, namespace, game version, description)</item>
    /// <item>Content editor (entry templates)</item>
    /// <item>Preview & export (generated file list, export as ZIP or folder)</item>
    /// </list>
    /// </summary>
    Control DataPackGeneratorPage()
    {
        // ── 步骤 1：基本信息表单 ──
        // Step 1: Basic information form.

        // 页面标题（随步骤切换更新）。
        // Page heading (updated as the step changes).
        var heading = T("", 18, true);

        // 数据包名称输入框（最长 100 字符）。
        // Data pack name input (max 100 characters).
        var name = Input(dataPackBasicDraft.Name);
        name.MaxLength = 100;

        // 命名空间输入框（最长 100 字符），用于避免覆盖原版内容。
        // Namespace input (max 100 characters), used to avoid overwriting vanilla content.
        var ns = Input(dataPackBasicDraft.Namespace);
        ns.MaxLength = 100;

        // 游戏版本下拉框（倒序排列，最新版本在前），初始无选中项。
        // Game version dropdown (reversed so the latest version is first), initially unselected.
        var version = Choice(DataPackGenerator.SupportedGameVersions.Reverse());
        version.SelectedIndex = -1;
        version.PlaceholderText = Ui("Select a game version");
        name.Tag = "datapack-name";
        ns.Tag = "datapack-namespace";
        version.Tag = "datapack-version";
        // 数据包格式标签：选择版本后自动显示对应的 pack_format 版本号。
        // Data pack format label: shows the corresponding pack_format version
        // after a game version is selected.
        var format = T("");
        version.SelectionChanged += (_, _) =>
        {
            if (version.SelectedItem is string value)
            {
                var (major, minor) = DataPackGenerator.GetDataPackFormat(value);
                format.Text =
                    Ui("Data pack format") + ": " + major + (minor == 0 ? "" : "." + minor);
            }
        };
        // 描述输入框（多行，最长 4000 字符）。
        // Description input (multi-line, max 4000 characters).
        var description = Input(dataPackBasicDraft.Description, null, true);
        description.MinHeight = 72;
        description.MaxLength = 4000;

        // 将当前表单值保存到草稿对象，供页面重渲染时恢复。
        // Saves the current form values into the draft object for restoration
        // on page re-render.
        void SaveBasic() =>
            dataPackBasicDraft = new(
                name.Text ?? "",
                version.SelectedItem as string ?? "",
                description.Text ?? "",
                ns.Text ?? ""
            );
        // 任何字段变更时自动保存草稿。
        // Auto-save the draft whenever any field changes.
        name.TextChanged += (_, _) => SaveBasic();
        ns.TextChanged += (_, _) => SaveBasic();
        description.TextChanged += (_, _) => SaveBasic();
        version.SelectionChanged += (_, _) => SaveBasic();

        // 恢复之前保存的游戏版本选择。
        // Restore the previously saved game version selection.
        version.SelectedItem = dataPackBasicDraft.GameVersion;
        var basics = Stack(
            Field("Data pack name", name),
            Field("Namespace", ns),
            T(
                "Use lowercase letters, numbers, underscores, hyphens or dots. Choose your own namespace to avoid replacing vanilla content.",
                12
            ),
            Field("Minecraft version", version),
            format,
            Field("Description", description)
        );
        // ── 步骤 2：内容编辑器 ──
        // Step 2: Content editor.

        // 构建条目编辑器（函数、 advancements、loot tables 等），
        // 通过闭包实时读取当前选中的游戏版本和命名空间。
        // Builds the entry editor (functions, advancements, loot tables, etc.),
        // reading the currently selected game version and namespace via closures.
        var entryEditor = BuildDataPackEntryEditor(
            () => version.SelectedItem as string ?? "",
            () => ns.Text ?? ""
        );
        var templates = entryEditor.View;
        // ── 步骤 3：预览与导出 ──
        // Step 3: Preview and export.

        // 生成文件列表下拉框：选择后在下方显示文件内容。
        // Generated files dropdown: selecting an entry shows its content below.
        var paths = new ComboBox
        {
            HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Stretch,
        };
        paths.Tag = "datapack-files";

        // 文件内容预览区（只读多行文本框）。
        // File content preview area (read-only multi-line text box).
        var content = Input("", null, true);
        content.IsReadOnly = true;
        content.Height = 180;
        content.MinHeight = 120;
        content.MaxHeight = 240;

        // "导出为 ZIP"复选框，默认勾选。
        // "Export as ZIP" checkbox, checked by default.
        var zip = new CheckBox { Content = Ui("Export as ZIP"), IsChecked = true };
        var preview = Stack(
            T(
                "Review the generated files before exporting. Existing files will never be overwritten.",
                12
            ),
            Field("Generated files", paths),
            content
        );
        // 状态标签：显示导出结果或错误信息，初始隐藏。
        // Status label: shows export results or error messages, initially hidden.
        var status = T("");
        status.IsVisible = false;

        // 导出完成后的输出目录路径，用于"打开文件夹"按钮。
        // Output directory path after export, used by the "Open folder" button.
        string? outputDirectory = null;
        var openOutput = Btn(
            "Open folder",
            () =>
            {
                if (outputDirectory != null)
                    Open(outputDirectory);
                return Task.CompletedTask;
            }
        );
        openOutput.IsVisible = false;
        // 当前步骤索引（0 = 基本信息，1 = 内容编辑，2 = 预览导出）。
        // Current step index (0 = basics, 1 = content editor, 2 = preview & export).
        var step = 0;

        // 预览阶段生成的文件字典（路径 → 内容），在"下一步"时填充。
        // Generated files dictionary (path → content), populated when advancing to preview.
        IReadOnlyDictionary<string, string>? files = null;

        // 经过预览确认的选项快照，导出时使用此快照而非实时表单值。
        // Snapshot of options confirmed during preview; used for export instead
        // of live form values.
        DataPackOptions? reviewed = null;

        /// <summary>
        /// 从当前表单读取数据包选项。
        /// <paramref name="includeTemplates"/> 为 true 时包含条目编辑器中的内容。
        /// Reads data pack options from the current form.
        /// When <paramref name="includeTemplates"/> is true, includes content
        /// from the entry editor.
        /// </summary>
        DataPackOptions Read(bool includeTemplates) =>
            new(
                name.Text ?? "",
                version.SelectedItem as string ?? "",
                description.Text ?? "",
                ns.Text ?? ""
            )
            {
                Entries = includeTemplates ? entryEditor.Read() : Array.Empty<DataPackEntry>(),
            };
        /// <summary>
        /// 将异常转换为本地化的错误消息并显示在状态标签中。
        /// 对 <see cref="ArgumentException"/> 按参数名映射为更友好的提示，
        /// 对 <see cref="DataPackJsonException"/> 附加行列号信息。
        /// Converts an exception into a localized error message and displays it
        /// in the status label. Maps <see cref="ArgumentException"/> by parameter
        /// name to friendlier messages, and appends line/column info for
        /// <see cref="DataPackJsonException"/>.
        /// </summary>
        void Error(Exception ex)
        {
            status.Text = Ui(
                ex is ArgumentException argument
                    ? argument.ParamName switch
                    {
                        "packName" => "Enter a valid pack directory name.",
                        "packNamespace" =>
                            "Enter a valid namespace using lowercase letters, numbers, underscores, hyphens or dots.",
                        "gameVersion" => "Select a supported game version.",
                        _ => ex.Message,
                    }
                    : ex.Message
            );
            if (ex is DataPackJsonException json)
                status.Text +=
                    " " + string.Format(Ui("Line {0}, column {1}"), json.Line, json.Column);
            status.IsVisible = true;
        }
        // ── 导航按钮与页面主体 ──
        // Navigation buttons and page body.

        StackPanel? body = null;
        WrapPanel navigation = null!;
        Button previous = null!,
            next = null!,
            export = null!;
        previous = Btn(
            "Previous",
            () =>
            {
                if (step <= 0)
                    return Task.CompletedTask;
                step--;
                Update();
                return Task.CompletedTask;
            }
        );
        // "下一步"按钮：验证输入、生成预览文件、推进步骤。
        // "Next" button: validates input, generates preview files, advances the step.
        next = Btn(
            "Next",
            () =>
            {
                try
                {
                    // 基本验证：名称和游戏版本为必填项。
                    // Basic validation: name and game version are required.
                    if (version.SelectedItem == null || string.IsNullOrWhiteSpace(name.Text))
                        throw new ArgumentException("Enter a pack name and select a game version.");

                    // 从表单读取选项（步骤 1 时包含条目内容），
                    // 调用生成器预览以验证并获取文件列表。
                    // Reads options from the form (including entries at step 1),
                    // calls the generator preview to validate and get the file list.
                    var options = Read(step == 1);
                    var generated = DataPackGenerator.Preview(options);
                    if (step == 1)
                    {
                        reviewed = options;
                        files = generated;
                        paths.ItemsSource = files.Keys.ToArray();
                        paths.SelectedIndex = 0;
                    }
                    step++;
                    Update();
                }
                catch (Exception ex)
                {
                    Error(ex);
                }
                return Task.CompletedTask;
            },
            true
        );
        // "导出数据包"按钮：将预览确认的选项导出为 ZIP 或文件夹。
        // "Export data pack" button: exports the preview-confirmed options as ZIP or folder.
        export = Btn(
            "Export data pack",
            async () =>
            {
                if (reviewed == null)
                    return;

                // 导出期间禁用整个页面，防止重复操作。
                // Disable the entire page during export to prevent duplicate operations.
                body!.IsEnabled = false;
                try
                {
                    var asZip = zip.IsChecked == true;
                    var destination = asZip
                        ? await SaveFile(reviewed.Name, ".zip")
                        : await Folder();
                    if (destination == null)
                        return;
                    var options = reviewed;
                    var target = await Task.Run(() =>
                        asZip
                            ? DataPackGenerator.ExportZip(destination, options)
                            : DataPackGenerator.CreateDataPack(destination, options)
                    );
                    outputDirectory = asZip ? Path.GetDirectoryName(target)! : target;
                    openOutput.IsVisible = true;
                    status.Text = Ui("Data pack exported") + ": " + target;
                    status.IsVisible = true;
                }
                catch (Exception ex)
                {
                    Error(ex);
                }
                finally
                {
                    body.IsEnabled = true;
                }
            },
            true
        );
        // 选择文件时更新内容预览区。
        // Updates the content preview area when a file is selected.
        paths.SelectionChanged += (_, _) =>
            content.Text = paths.SelectedItem is string path && files != null ? files[path] : "";

        // 导航栏：[上一步 | 下一步 | 导出为ZIP | 导出数据包]
        // Navigation bar: [Previous | Next | Export as ZIP | Export data pack]
        navigation = Row(previous, next, zip, export);
        body = Stack(
            heading,
            basics,
            templates,
            preview,
            status,
            openOutput,
            navigation,
            T(
                "Install: put the exported ZIP or pack folder into your world's datapacks folder. Enter the world and run /reload, then /datapack list. Commands require permission. Back up your world before testing.",
                12
            ),
            T(
                "Test your own entry IDs with /function namespace:path, /advancement grant @s only namespace:path or /loot give @s loot namespace:path where supported. Full source is not automatically converted when changing game versions.",
                12
            )
        );
        // 注册按钮可用性规则（"上一步"仅在非首步时可用）。
        // Registers button availability rules ("Previous" is only enabled past step 0).
        buttonAvailability.Add(previous, () => step > 0);
        previous.Tag = "datapack-previous";
        next.Tag = "datapack-next";
        export.Tag = "datapack-export";

        /// <summary>
        /// 根据当前步骤更新页面可见性：标题、各步骤面板、
        /// 导航按钮位置以及状态标签位置。
        /// Updates page visibility based on the current step: heading,
        /// per-step panels, navigation button positions, and status label position.
        /// </summary>
        void Update()
        {
            heading.Text = Ui(
                new[] { "1. Basic information", "2. Content editor", "3. Preview and export" }[step]
            );
            basics.IsVisible = step == 0;
            templates.IsVisible = step == 1;
            preview.IsVisible = step == 2;
            previous.IsEnabled = step > 0;
            previous.IsVisible = step > 0;
            next.IsVisible = step < 2;
            export.IsVisible = step == 2;
            zip.IsVisible = step == 2;
            body!.Children.Remove(navigation);
            body.Children.Insert(step == 2 ? 1 : body.Children.Count - 2, navigation);
            body.Children.Remove(status);
            body.Children.Insert(step == 2 ? 2 : 1, status);
            status.IsVisible = false;
            openOutput.IsVisible = false;
        }
        Update();
        return Card(body);
    }
}
