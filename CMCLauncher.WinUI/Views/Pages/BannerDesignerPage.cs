// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（partial）：横幅设计器页面部分，提供游戏横幅的可视化编辑界面。
//
// Main  window  (partial):  the  banner  designer  page,  providing  a  visual 
// editing  interface  for  game  banners.
// ============================================================================

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;

namespace CMCLauncher.WinUI;

public sealed partial class MainWindow
{
    Func<ContentDialog, Task<ContentDialogResult>>? bannerPatternDialogOverride;

    void BannerDesignerPage()
    {
        Header("Banner designer", "Design and preview Minecraft banners.");
        var design = new BannerDesign();
        var preview = new Canvas { Width = 100, Height = 200, VerticalAlignment = VerticalAlignment.Top };
        var layers = new StackPanel { Spacing = 4 };
        var baseDye = DyePicker("Banner base color", 0);
        var legacy = new CheckBox { Content = Ui("Java 1.13–1.20.4 (legacy NBT)") };
        var output = new TextBox
        {
            Header = Ui("Give command"),
            Tag = "banner-command",
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
        };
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
        var copy = Action("Copy", (_, _) =>
        {
            if (!DesktopClipboard.TrySetText(WinRT.Interop.WindowNative.GetWindowHandle(this), output.Text, out var failure))
                throw new IOException(failure);
            ShowToast(Ui("Copied"));
        });
        var editor = new StackPanel
        {
            Spacing = 8,
            Children = { baseDye, Buttons(add, undo), layers },
        };
        var layout = new Grid { ColumnSpacing = 20 };
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new ColumnDefinition());
        layout.Children.Add(preview);
        Grid.SetColumn(editor, 1);
        layout.Children.Add(editor);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(preview, Ui("Banner preview"));
        PageBody.Children.Add(Card(layout));
        PageBody.Children.Add(Card(new StackPanel { Spacing = 8, Children = { legacy, output, copy } }));

        baseDye.SelectionChanged += (_, _) =>
        {
            if (baseDye.SelectedIndex >= 0)
                design.SetBase(BannerDesign.Dyes[baseDye.SelectedIndex]);
            Refresh();
        };
        legacy.Checked += (_, _) => RefreshCommand();
        legacy.Unchecked += (_, _) => RefreshCommand();
        Refresh();

        BelowComboBox DyePicker(string label, int index) => new()
        {
            Header = Ui(label),
            ItemsSource = BannerDesign.Dyes.Select(dye => Ui(dye.Label)).ToArray(),
            SelectedIndex = index,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        async Task PickPattern()
        {
            if (design.Layers.Count >= BannerDesign.MaxLayers)
                return;
            var search = new TextBox { PlaceholderText = Ui("Search banner patterns"), Tag = "banner-search" };
            var dye = DyePicker("Banner pattern color", 15);
            var patterns = new ListBox { Height = Math.Clamp(Content.XamlRoot.Size.Height - 320, 120, 260) };
            var sample = new Canvas { Width = 100, Height = 200, VerticalAlignment = VerticalAlignment.Center };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(search, Ui("Search banner patterns"));
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(patterns, Ui("Banner pattern"));
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(sample, Ui("Banner preview"));
            var chooser = new StackPanel { Spacing = 8, Children = { search, patterns, dye } };
            var content = new Grid { ColumnSpacing = 20 };
            content.ColumnDefinitions.Add(new ColumnDefinition());
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            content.Children.Add(chooser);
            Grid.SetColumn(sample, 1);
            content.Children.Add(sample);
            var dialog = new ContentDialog
            {
                XamlRoot = Content.XamlRoot,
                RequestedTheme = lightTheme ? ElementTheme.Light : ElementTheme.Dark,
                Title = Ui("Banner pattern"),
                Content = content,
                PrimaryButtonText = Ui("Add pattern"),
                CloseButtonText = Ui("Cancel"),
                DefaultButton = ContentDialogButton.Primary,
            };
            if (store.Config.Settings.ColorPreset != "native")
            {
                dialog.Background = ComboSurfaceBrush;
                dialog.Foreground = ComboTextBrush;
                dialog.Resources["ContentDialogBackground"] = ComboSurfaceBrush;
                dialog.Resources["ContentDialogForeground"] = ComboTextBrush;
            }
            var width = Math.Min(540, Math.Max(0, Content.XamlRoot.Size.Width - 48));
            dialog.Resources["ContentDialogMinWidth"] = width;
            dialog.Resources["ContentDialogMaxWidth"] = width;
            IReadOnlyList<BannerDesign.Pattern> matches = [];
            BannerDesign.Layer? candidate = null;
            BannerDesign.Layer? confirmed = null;
            dialog.PrimaryButtonClick += (_, _) => confirmed = candidate;
            search.TextChanged += (_, _) => FilterPatterns();
            patterns.SelectionChanged += (_, _) => RefreshSample();
            dye.SelectionChanged += (_, _) => RefreshSample();
            FilterPatterns();

            var result = bannerPatternDialogOverride == null
                ? await dialog.ShowAsync()
                : await bannerPatternDialogOverride(dialog);
            if (result == ContentDialogResult.Primary && confirmed != null)
            {
                design.Add(confirmed.Pattern, confirmed.Dye);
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
                dialog.IsPrimaryButtonEnabled = hasSelection;
                candidate = hasSelection
                    ? new BannerDesign.Layer(matches[patterns.SelectedIndex], BannerDesign.Dyes[dye.SelectedIndex])
                    : null;
                DrawBanner(sample, candidate);
            }
        }

        void RefreshCommand() => output.Text = design.GiveCommand(legacy.IsChecked == true);

        void DrawBanner(Canvas canvas, BannerDesign.Layer? candidate = null)
        {
            canvas.Background = new SolidColorBrush(RawColor(design.Base.Color));
            canvas.Children.Clear();
            foreach (var layer in design.Layers)
                DrawLayer(layer);
            if (candidate != null)
                DrawLayer(candidate);

            void DrawLayer(BannerDesign.Layer layer) =>
            canvas.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
            {
                Data = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), layer.Pattern.Geometry),
                Width = canvas.Width,
                Height = canvas.Height,
                Stretch = Stretch.None,
                Fill = new SolidColorBrush(RawColor(layer.Dye.Color)),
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
                var remove = Action("Remove", (_, _) => { design.RemoveAt(layerIndex); Refresh(); });
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(remove, $"{Ui("Remove")} {label}");
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                row.Children.Add(remove);
                row.Children.Add(Text(label));
                layers.Children.Add(row);
            }
            add.IsEnabled = design.Layers.Count < BannerDesign.MaxLayers;
            undo.IsEnabled = design.CanUndo;
            RefreshCommand();
        }
    }
}