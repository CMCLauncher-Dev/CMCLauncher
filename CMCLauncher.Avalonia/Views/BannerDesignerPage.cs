// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（partial）：横幅设计器页面部分，提供游戏横幅的可视化编辑界面。
//
// Main  window  (partial):  the  banner  designer  page,  providing  a  visual 
// editing  interface  for  game  banners.
// ============================================================================

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace CMCLauncher.Avalonia.Views;

public sealed partial class MainWindow
{
    // 构建横幅设计器页面：左侧为横幅实时预览画布，右侧为编辑区
    // （基础颜色选择、添加/撤销图案、图层列表），下方卡片提供
    // 旧版 NBT 选项与 /give 命令输出及复制按钮。
    // Builds the banner designer page: a live banner preview canvas on the left and an
    // editor on the right (base color picker, add/undo pattern, layer list), with a
    // card below offering the legacy NBT option and the /give command output with copy.
    Control BannerDesignerPage()
    {
        // 横幅设计模型：记录基础颜色与图案图层，支持撤销。
        // Banner design model: tracks the base color and pattern layers, with undo support.
        var design = new BannerDesign();
        // 预览画布：100x200 像素，顶部对齐。
        // Preview canvas: 100x200 pixels, top-aligned.
        var preview = new Canvas { Width = 100, Height = 200, VerticalAlignment = VerticalAlignment.Top };
        // 图层列表容器。
        // Layer list container.
        var layers = Stack();
        // 基础颜色染料选择器（默认第一项）。
        // Base color dye picker (defaults to the first entry).
        var baseDye = DyePicker(0);
        // 旧版 NBT 格式复选框（Java 1.13–1.20.4）。
        // Legacy NBT format checkbox (Java 1.13–1.20.4).
        var legacy = new CheckBox { Content = Ui("Java 1.13–1.20.4 (legacy NBT)") };
        // /give 命令输出框：只读、自动换行。
        // /give command output box: read-only with word wrap.
        var output = Input(multiline: true);
        output.IsReadOnly = true;
        output.TextWrapping = TextWrapping.Wrap;
        var add = new Button { Content = Ui("Add pattern") };
        var undo = new Button { Content = Ui("Undo banner edit") };
        // 添加图案：打开图案选择对话框，期间禁用按钮防止重复点击。
        // Add pattern: opens the pattern chooser dialog, disabling the button while it is open.
        add.Click += async (_, _) =>
        {
            add.IsEnabled = false;
            try { await PickPattern(); }
            catch (Exception ex) { await Error(ex); }
            finally { add.IsEnabled = design.Layers.Count < BannerDesign.MaxLayers; }
        };
        // 撤销上一次编辑并刷新界面。
        // Undoes the last edit and refreshes the UI.
        undo.Click += (_, _) =>
        {
            design.Undo();
            Refresh();
        };
        // 复制按钮：将 /give 命令写入剪贴板并弹出提示。
        // Copy button: writes the /give command to the clipboard and shows a toast.
        var copy = Btn("Copy", async () =>
        {
            if (Clipboard == null)
                throw new IOException(Ui("Clipboard is unavailable."));
            await Clipboard.SetTextAsync(output.Text!);
            ShowToast(Ui("Copied"));
        });
        // 编辑区：基础颜色字段、添加/撤销按钮行、图层列表。
        // Editor area: base color field, add/undo button row, layer list.
        var editor = Stack(Field("Banner base color", baseDye), Row(add, undo), layers);
        // 页面布局：两列网格，左列预览、右列编辑器。
        // Page layout: two-column grid, preview in the left column and editor in the right.
        var layout = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 20 };
        layout.Children.Add(preview);
        Grid.SetColumn(editor, 1);
        layout.Children.Add(editor);
        global::Avalonia.Automation.AutomationProperties.SetName(preview, Ui("Banner preview"));

        // 基础颜色变化时更新设计模型并刷新。
        // Updates the design model and refreshes when the base color changes.
        baseDye.SelectionChanged += (_, _) =>
        {
            if (baseDye.SelectedIndex >= 0)
                design.SetBase(BannerDesign.Dyes[baseDye.SelectedIndex]);
            Refresh();
        };
        // 旧版 NBT 选项变化时重新生成命令。
        // Regenerates the command when the legacy NBT option changes.
        legacy.IsCheckedChanged += (_, _) => RefreshCommand();
        Refresh();
        return Stack(Card(layout), Card(Stack(legacy, Field("Give command", output), copy)));

        // 创建染料选择下拉框，选项为全部染料的本地化名称。
        // Creates a dye picker combo box whose items are the localized names of all dyes.
        ComboBox DyePicker(int index) => new()
        {
            ItemsSource = BannerDesign.Dyes.Select(dye => Ui(dye.Label)).ToArray(),
            SelectedIndex = index,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        // 打开图案选择对话框：包含搜索框、图案列表、染料选择与实时样例预览；
        // 用户确认后向设计模型添加新图层。
        // Opens the pattern chooser dialog: a search box, pattern list, dye picker and a
        // live sample preview; on confirmation a new layer is added to the design model.
        async Task PickPattern()
        {
            // 已达最大图层数时直接返回。
            // Returns immediately when the maximum layer count is reached.
            if (design.Layers.Count >= BannerDesign.MaxLayers)
                return;
            var search = Input(watermark: "Search banner patterns");
            var dye = DyePicker(15);
            // 图案列表高度随窗口高度自适应，限制在 120-260 之间。
            // Pattern list height adapts to the window height, clamped to 120-260.
            var patterns = new ListBox { Height = Math.Clamp(Bounds.Height - 320, 120, 260) };
            // 样例预览画布：100x200，垂直居中。
            // Sample preview canvas: 100x200, vertically centered.
            var sample = new Canvas { Width = 100, Height = 200, VerticalAlignment = VerticalAlignment.Center };
            global::Avalonia.Automation.AutomationProperties.SetName(search, Ui("Search banner patterns"));
            global::Avalonia.Automation.AutomationProperties.SetName(patterns, Ui("Banner pattern"));
            global::Avalonia.Automation.AutomationProperties.SetName(sample, Ui("Banner preview"));
            var chooser = Stack(search, patterns, Field("Banner pattern color", dye));
            var content = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 20 };
            content.Children.Add(chooser);
            Grid.SetColumn(sample, 1);
            content.Children.Add(sample);

            // 当前搜索命中的图案集合。
            // The set of patterns matching the current search.
            IReadOnlyList<BannerDesign.Pattern> matches = [];
            search.TextChanged += (_, _) => FilterPatterns();
            patterns.SelectionChanged += (_, _) => RefreshSample();
            dye.SelectionChanged += (_, _) => RefreshSample();
            FilterPatterns();

            // 对话框确认后（且图案与染料均已选择）添加图层并刷新。
            // After the dialog is confirmed (with both pattern and dye selected), adds the layer and refreshes.
            if (await Dialog("Banner pattern", content, true, confirmLabel: "Add pattern", requiredSelection: patterns)
                && patterns.SelectedIndex >= 0 && dye.SelectedIndex >= 0)
            {
                design.Add(matches[patterns.SelectedIndex], BannerDesign.Dyes[dye.SelectedIndex]);
                Refresh();
            }

            // 按搜索词过滤图案列表，并尽量保持原有选中项。
            // Filters the pattern list by search terms, preserving the previous selection when possible.
            void FilterPatterns()
            {
                var selected = patterns.SelectedItem as string;
                var terms = ToolboxFilter.SearchTerms(search.Text);
                matches = BannerDesign.Patterns.Where(entry => ToolboxFilter.Matches(
                    0, 0, terms, $"{entry.Id} {entry.Label} {Ui(entry.Label)}")).ToArray();
                var names = matches.Select(entry => Ui(entry.Label)).ToArray();
                patterns.ItemsSource = names;
                patterns.SelectedIndex = names.Length == 0 ? -1 : Math.Max(0, Array.IndexOf(names, selected));
                RefreshSample();
            }

            // 根据当前选中的图案与染料刷新样例预览。
            // Refreshes the sample preview based on the currently selected pattern and dye.
            void RefreshSample()
            {
                var hasSelection = patterns.SelectedIndex >= 0 && dye.SelectedIndex >= 0;
    
                var candidate = hasSelection
                    ? new BannerDesign.Layer(matches[patterns.SelectedIndex], BannerDesign.Dyes[dye.SelectedIndex])
                    : null;
                DrawBanner(sample, candidate);
            }
        }

        // 重新生成 /give 命令文本（根据是否勾选旧版 NBT）。
        // Regenerates the /give command text (depending on whether legacy NBT is checked).
        void RefreshCommand() => output.Text = design.GiveCommand(legacy.IsChecked == true);

        // 在画布上绘制横幅：先铺基础颜色背景，再依次绘制各图层，
        // 最后叠加候选图层（用于选择对话框中的实时预览）。
        // Draws the banner on a canvas: fills the base color background, draws each layer
        // in order, then overlays the candidate layer (for the live preview in the chooser).
        void DrawBanner(Canvas canvas, BannerDesign.Layer? candidate = null)
        {
            canvas.Background = new SolidColorBrush(Color.Parse(design.Base.Color));
            canvas.Children.Clear();
            foreach (var layer in design.Layers)
                DrawLayer(layer);
            if (candidate != null)
                DrawLayer(candidate);

            // 将单个图层绘制为矢量路径，填充对应染料颜色。
            // Draws a single layer as a vector path filled with the corresponding dye color.
            void DrawLayer(BannerDesign.Layer layer) =>
            canvas.Children.Add(new global::Avalonia.Controls.Shapes.Path
            {
                Data = PathGeometry.Parse(layer.Pattern.Geometry),
                Width = canvas.Width,
                Height = canvas.Height,
                Stretch = Stretch.None,
                Fill = new SolidColorBrush(Color.Parse(layer.Dye.Color)),
            });
        }

        // 刷新整个页面：同步基础颜色选择、重绘预览、重建图层列表
        // （含删除按钮）、更新按钮可用状态并重新生成命令。
        // Refreshes the whole page: syncs the base color selection, redraws the preview,
        // rebuilds the layer list (with remove buttons), updates button states and regenerates the command.
        void Refresh()
        {
            baseDye.SelectedIndex = design.Base.LegacyId;
            DrawBanner(preview);
            layers.Children.Clear();
            for (var index = 0; index < design.Layers.Count; index++)
            {
                var layer = design.Layers[index];
                var layerIndex = index;
                var label = $"{index + 1}. {Ui(layer.Pattern.Label)} · {Ui(layer.Dye.Label)}";
                var remove = new Button { Content = Ui("Remove") };
                // 删除按钮：移除对应图层后刷新。
                // Remove button: removes the corresponding layer and refreshes.
                remove.Click += (_, _) => { design.RemoveAt(layerIndex); Refresh(); };
                global::Avalonia.Automation.AutomationProperties.SetName(remove, $"{Ui("Remove")} {label}");
                layers.Children.Add(Row(T(label), remove));
            }
            add.IsEnabled = design.Layers.Count < BannerDesign.MaxLayers;
            undo.IsEnabled = design.CanUndo;
            RefreshCommand();
        }
    }
}
