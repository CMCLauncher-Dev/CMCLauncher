// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（partial）：横幅设计器的  UI  验证部分。
//
// Main  window  (partial):  UI  verification  for  the  banner  designer.
// ============================================================================

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;

namespace CMCLauncher.WinUI;

public sealed partial class MainWindow
{
    async Task VerifyBannerDesigner(Action<bool, string> check)
    {
        page = "toolbox";
        await RenderAsync();
        var tool = Descendants(PageBody).OfType<Button>().Single(button =>
            Equals(button.Tag, "toolbox-open:banner-designer"));
        Invoke(tool);
        for (var attempt = 0; attempt < 40 && page != "banner-designer"; attempt++)
            await Task.Delay(20);
        check(page == "banner-designer" && PageBackButton.Visibility == Visibility.Visible,
            "banner designer opens from toolbox with back navigation");

        var output = Descendants(PageBody).OfType<TextBox>().Single(box => Equals(box.Tag, "banner-command"));
        var add = Descendants(PageBody).OfType<Button>().Single(button => Equals(button.Content, Ui("Add pattern")));
        var undo = Descendants(PageBody).OfType<Button>().Single(button => Equals(button.Content, Ui("Undo banner edit")));
        var preview = Descendants(PageBody).OfType<Canvas>().Single();
        var initialCommand = output.Text;

        bannerPatternDialogOverride = async dialog =>
        {
            Exception? dialogFailure = null;
            dialog.Opened += async (_, _) =>
            {
                try
                {
                    var expectedTheme = lightTheme ? ElementTheme.Light : ElementTheme.Dark;
                    check(dialog.RequestedTheme == expectedTheme && dialog.ActualTheme == expectedTheme,
                        "banner pattern dialog follows the launcher theme");
                    if (store.Config.Settings.ColorPreset != "native")
                        check(ReferenceEquals(dialog.Background, ComboSurfaceBrush)
                            && ReferenceEquals(dialog.Foreground, ComboTextBrush),
                            "banner pattern dialog follows the custom palette");
                    var content = (Grid)dialog.Content;
                    var chooser = (StackPanel)content.Children[0];
                    var search = chooser.Children.OfType<TextBox>().Single();
                    var patterns = chooser.Children.OfType<ListBox>().Single();
                    var dye = chooser.Children.OfType<ComboBox>().Single();
                    var sample = (Canvas)content.Children[1];
                    check(Grid.GetColumn(chooser) == 0 && Grid.GetColumn(sample) == 1,
                        "banner chooser places search, list and color beside the preview");
                    foreach (var pattern in BannerDesign.Patterns)
                    {
                        search.Text = pattern.Id;
                        await WaitFor(() => Equals(patterns.SelectedItem, Ui(pattern.Label)));
                        check(sample.Children.Count == 1 && output.Text == initialCommand,
                            $"banner dialog previews {pattern.Id} before applying it");
                    }
                    search.Text = "no such pattern";
                    await WaitFor(() => !dialog.IsPrimaryButtonEnabled);
                    check(sample.Children.Count == 0, "empty pattern search clears preview and disables confirmation");
                    search.Text = "stripe_top";
                    await WaitFor(() => dialog.IsPrimaryButtonEnabled);
                    dye.SelectedIndex = 14;
                    var confirm = Descendants(dialog).OfType<Button>().Single(button =>
                        Equals(button.Content, Ui("Add pattern")));
                    Invoke(confirm);
                }
                catch (Exception ex)
                {
                    dialogFailure = ex;
                    dialog.Hide();
                }
            };
            var result = await dialog.ShowAsync();
            if (dialogFailure != null)
                throw dialogFailure;
            return result;
        };
        try
        {
            Invoke(add);
            await WaitFor(() => preview.Children.Count == 1);
            check(output.Text.Contains("pattern:\"minecraft:stripe_top\",color:\"red\""),
                "confirming the banner dialog applies the selected pattern and color");
            bannerPatternDialogOverride = _ => Task.FromResult(ContentDialogResult.None);
            Invoke(add);
            await WaitFor(() => add.IsEnabled);
            check(preview.Children.Count == 1, "canceling the banner dialog leaves the design unchanged");
        }
        finally
        {
            bannerPatternDialogOverride = null;
        }
        var legacy = Descendants(PageBody).OfType<CheckBox>().Single();
        legacy.IsChecked = true;
        check(output.Text == "/give @s minecraft:white_banner{BlockEntityTag:{Patterns:[{Pattern:\"ts\",Color:14}]}} 1",
            "banner designer exports legacy Java NBT");
        Invoke(undo);
        await WaitFor(() => output.Text == initialCommand);
        Invoke(PageBackButton);
        for (var attempt = 0; attempt < 40 && page != "toolbox"; attempt++)
            await Task.Delay(20);
        check(page == "toolbox", "banner designer returns to toolbox");

        static async Task WaitFor(Func<bool> condition)
        {
            for (var attempt = 0; attempt < 125 && !condition(); attempt++)
                await Task.Delay(20);
            if (!condition())
                throw new IOException("Banner designer control did not update.");
        }

        static void Invoke(Button button) =>
            ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
    }
}