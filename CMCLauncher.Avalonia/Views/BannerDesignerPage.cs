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
    Control BannerDesignerPage()
    {
        var design = new BannerDesign();
        var preview = new Canvas { Width = 100, Height = 200, VerticalAlignment = VerticalAlignment.Top };
        var layers = Stack();
        var baseDye = DyePicker(0);
        var legacy = new CheckBox { Content = Ui("Java 1.13–1.20.4 (legacy NBT)") };
        var output = Input(multiline: true);
        output.IsReadOnly = true;
        output.TextWrapping = TextWrapping.Wrap;
        var add = new Button { Content = Ui("Add pattern") };
        var undo = new Button { Content = Ui("Undo banner edit") };
        add.Click += async (_, _) =>
        {
            add.IsEnabled = false;
            try { await PickPattern(); }
            catch (Exception ex) { await Error(ex); }
            finally { add.IsEnabled = design.Layers.Count < BannerDesign.MaxLayers; }
        };
        undo.Click += (_, _) =>
        {
            design.Undo();
            Refresh();
        };
        var copy = Btn("Copy", async () =>
        {
            if (Clipboard == null)
                throw new IOException(Ui("Clipboard is unavailable."));
            await Clipboard.SetTextAsync(output.Text!);
            ShowToast(Ui("Copied"));
        });
        var editor = Stack(Field("Banner base color", baseDye), Row(add, undo), layers);
        var layout = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 20 };
        layout.Children.Add(preview);
        Grid.SetColumn(editor, 1);
        layout.Children.Add(editor);
        global::Avalonia.Automation.AutomationProperties.SetName(preview, Ui("Banner preview"));

        baseDye.SelectionChanged += (_, _) =>
        {
            if (baseDye.SelectedIndex >= 0)
                design.SetBase(BannerDesign.Dyes[baseDye.SelectedIndex]);
            Refresh();
        };
        legacy.IsCheckedChanged += (_, _) => RefreshCommand();
        Refresh();
        return Stack(Card(layout), Card(Stack(legacy, Field("Give command", output), copy)));

        ComboBox DyePicker(int index) => new()
        {
            ItemsSource = BannerDesign.Dyes.Select(dye => Ui(dye.Label)).ToArray(),
            SelectedIndex = index,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        async Task PickPattern()
        {
            if (design.Layers.Count >= BannerDesign.MaxLayers)
                return;
            var search = Input(watermark: "Search banner patterns");
            var dye = DyePicker(15);
            var patterns = new ListBox { Height = Math.Clamp(Bounds.Height - 320, 120, 260) };
            var sample = new Canvas { Width = 100, Height = 200, VerticalAlignment = VerticalAlignment.Center };
            global::Avalonia.Automation.AutomationProperties.SetName(search, Ui("Search banner patterns"));
            global::Avalonia.Automation.AutomationProperties.SetName(patterns, Ui("Banner pattern"));
            global::Avalonia.Automation.AutomationProperties.SetName(sample, Ui("Banner preview"));
            var chooser = Stack(search, patterns, Field("Banner pattern color", dye));
            var content = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 20 };
            content.Children.Add(chooser);
            Grid.SetColumn(sample, 1);
            content.Children.Add(sample);

            IReadOnlyList<BannerDesign.Pattern> matches = [];
            search.TextChanged += (_, _) => FilterPatterns();
            patterns.SelectionChanged += (_, _) => RefreshSample();
            dye.SelectionChanged += (_, _) => RefreshSample();
            FilterPatterns();

            if (await Dialog("Banner pattern", content, true, confirmLabel: "Add pattern", requiredSelection: patterns)
                && patterns.SelectedIndex >= 0 && dye.SelectedIndex >= 0)
            {
                design.Add(matches[patterns.SelectedIndex], BannerDesign.Dyes[dye.SelectedIndex]);
                Refresh();
            }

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

            void RefreshSample()
            {
                var hasSelection = patterns.SelectedIndex >= 0 && dye.SelectedIndex >= 0;
    
                var candidate = hasSelection
                    ? new BannerDesign.Layer(matches[patterns.SelectedIndex], BannerDesign.Dyes[dye.SelectedIndex])
                    : null;
                DrawBanner(sample, candidate);
            }
        }

        void RefreshCommand() => output.Text = design.GiveCommand(legacy.IsChecked == true);

        void DrawBanner(Canvas canvas, BannerDesign.Layer? candidate = null)
        {
            canvas.Background = new SolidColorBrush(Color.Parse(design.Base.Color));
            canvas.Children.Clear();
            foreach (var layer in design.Layers)
                DrawLayer(layer);
            if (candidate != null)
                DrawLayer(candidate);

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