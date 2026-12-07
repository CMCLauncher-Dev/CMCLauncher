// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（partial）：玩家头像（Pfp）的  UI  验证部分。
//
// Main  window  (partial):  UI  verification  for  the  player  pfp.
// ============================================================================

using Avalonia.Controls;
using Avalonia.VisualTree;

namespace CMCLauncher.Avalonia.Views;

public sealed partial class MainWindow
{
    // 验证玩家头像（Pfp）页面与 WinUI 的 UI 一致性：
    // 背景模式选项、渐变控件可见性、滑块默认值、导出按钮门控、卡片布局。
    // Verifies the player pfp page UI parity with WinUI:
    // background mode options, gradient control visibility, slider defaults,
    // export button gating, and card layout.
    async Task VerifyPfpParity(List<string> checks)
    {
        await Navigate("pfp");
        var controls = pageContent.GetVisualDescendants().OfType<Control>().ToArray();
        var background = controls.OfType<ComboBox>().Single(c => Equals(c.Tag, "pfp-background"));
        var gradient = controls.OfType<CheckBox>().Single(c => Equals(c.Tag, "pfp-gradient"));
        var options = controls.Single(c => Equals(c.Tag, "pfp-gradient-options"));
        var export = controls.OfType<Button>().Single(c => Equals(c.Tag, "pfp-export"));
        // 断言：默认状态与 WinUI 一致（4 种背景、默认选中透明、无皮肤时禁止导出、渐变选项隐藏）。
        // Assert: defaults match WinUI (4 backgrounds, transparent selected,
        // export disabled without a skin, gradient options hidden).
        if (
            background.ItemCount != 4
            || background.SelectedIndex != 3
            || export.IsEnabled
            || options.IsVisible
        )
            throw new IOException("Avatar controls do not match WinUI defaults.");
        // 勾选渐变后选项区应展开；切回透明背景后渐变选项应隐藏且导出保持禁用。
        // After enabling gradient the options should expand; switching back to
        // transparent should hide gradient options and keep export disabled.
        gradient.IsChecked = true;
        if (!options.IsVisible)
            throw new IOException("Avatar gradient controls did not expand.");
        background.SelectedIndex = 0;
        if (options.IsVisible || export.IsEnabled)
            throw new IOException(
                "Transparent avatars expose gradient controls or allow export without a skin."
            );
        // 断言：内边距（0-40，默认 12）与角度（0-360，默认 90）滑块与 WinUI 一致。
        // Assert: padding (0-40, default 12) and angle (0-360, default 90)
        // sliders match WinUI.
        var sliders = controls.OfType<Slider>().ToArray();
        if (
            !sliders.Any(s => s.Maximum == 40 && s.Value == 12)
            || !sliders.Any(s => s.Maximum == 360 && s.Value == 90)
        )
            throw new IOException("Avatar padding and angle sliders differ from WinUI.");
        // 断言：预览与控件分别使用独立卡片（2 个 Border）。
        // Assert: preview and controls use separate cards (2 Borders).
        var layout = controls.OfType<Grid>().Single(c => Equals(c.Tag, "pfp-layout"));
        if (layout.Children.OfType<Border>().Count() != 2)
            throw new IOException("Avatar preview and controls must use separate cards.");
        checks.Add(
            "PASS WinUI avatar background modes, gradient visibility, sliders and export gating"
        );
    }
}
