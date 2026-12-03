// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口扩展（partial）：提供界面外观相关的自动化验证方法。本文件包含针对透明度、滚动条外观、玻璃效果（Liquid  Glass）等个性化设置的 
// UI  验证逻辑，用于确保设置项在界面上正确生效并持久化。
//
// Main  window  (partial):  provides  automated  verification  methods  for 
// interface  appearance.  Contains  UI  verification  logic  for 
// personalization  settings  such  as  transparency,  scrollbar  appearance, 
// and  glass  effects  (Liquid  Glass),  ensuring  settings  take  effect  and 
// persist.
// ============================================================================

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace CMCLauncher.WinUI;

/// <summary>
/// 主窗口扩展（partial）：提供界面外观相关的自动化验证方法。
/// 本文件包含针对透明度、滚动条外观、玻璃效果（Liquid Glass）等
/// 个性化设置的 UI 验证逻辑，用于确保设置项在界面上正确生效并持久化。
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>
    /// 验证卡片透明度与选中项透明度设置是否正确生效并持久化。
    /// 分别在 Mica 效果关闭和开启两种状态下检查透明度应用，
    /// 并确认两项设置独立保存互不影响。
    /// </summary>
    /// <param name="check">断言回调，接收验证结果（是否通过）和描述信息。</param>
    async Task VerifySurfaceOpacity(Action<bool, string> check)
    {
        var settings = store.Config.Settings;
        // 保存原始设置，以便在 finally 中恢复
        var original = (settings.CardOpacityPercent, settings.SelectionOpacityPercent, settings.MicaEffect);
        try
        {
            // 关闭 Mica 效果，排除其对透明度的干扰
            settings.MicaEffect = false;
            page = "personalization";
            await RenderAsync();
            // 辅助函数：根据 Tag 查找个性化页面中的 Slider 控件
            Slider Find(string tag) => AppearanceElements(PageBody).OfType<Slider>()
                .Single(slider => Equals(slider.Tag, tag));
            // 设置卡片透明度为 40%，选中项透明度为 65%
            Find("card-opacity").Value = 40;
            Find("selected-item-opacity").Value = 65;
            // 分别在 Mica 关闭和开启两种状态下验证透明度应用
            foreach (var glass in new[] { false, true })
            {
                settings.MicaEffect = glass;
                ApplyTheme();
                // 40% 透明度对应 Alpha = 102（255 × 0.4 ≈ 102）
                check(themeCards[0].Background is SolidColorBrush { Color.A: 102 },
                    $"card opacity applies with glass setting {glass}");
                // 验证选中项的四种状态（普通、悬停、按下、禁用）透明度均为 0.65，
                // 同时悬停状态保持不透明，导航选中项背景透明度也为 0.65
                var selectedBrushes = new[] { ComboSelectedBrush, ComboSelectedHoverBrush, ComboSelectedPressedBrush, ComboSelectedDisabledBrush };
                var selectedNavigation = navigationButtonPalettes.Values.Where(palette => palette.Selected).ToArray();
                check(selectedBrushes.All(brush => Math.Abs(brush.Opacity - .65) < .001)
                    && ComboHoverBrush.Opacity == 1
                    && selectedNavigation.Any(palette => Math.Abs(palette.Background.Opacity - .65) < .001),
                    $"selected item opacity applies to navigation and dropdown states with glass setting {glass} (dropdown {ComboSelectedBrush.Opacity}, navigation {selectedNavigation.FirstOrDefault()?.Background.Opacity})");
            }
            // 等待设置持久化后，重新加载配置验证两项透明度独立保存
            await Task.Delay(400);
            var loaded = new Store(store.Root).Config.Settings;
            check(loaded.CardOpacityPercent == 40 && loaded.SelectionOpacityPercent == 65,
                "card and selected item opacity are saved independently");
        }
        finally
        {
            // 恢复原始设置并重新应用主题
            (settings.CardOpacityPercent, settings.SelectionOpacityPercent, settings.MicaEffect) = original;
            await store.Save();
            ApplyTheme();
        }
    }

    /// <summary>
    /// 验证滚动条外观、玻璃效果（Liquid Glass）相关设置是否正确生效并持久化。
    /// 覆盖场景包括：
    /// - 滚动条与玻璃效果开关的布局位置
    /// - 玻璃选项面板的显示/隐藏联动
    /// - 玻璃透明度滑块与背景模糊开关的独立控制
    /// - 卡片边框的即时隐藏与持久化
    /// - 关闭玻璃后恢复普通边框
    /// - 滚动条启用后的可见性、可交互性及滑块尺寸/颜色
    /// - 隐藏滚动条后页面滚动功能仍正常
    /// </summary>
    /// <param name="check">断言回调，接收验证结果（是否通过）和描述信息。</param>
    async Task VerifyScrollBarAppearance(Action<bool, string> check)
    {
        var savedPage = page;
        var settings = store.Config.Settings;
        // 保存所有相关设置的原始值，以便在 finally 中恢复
        var savedSetting = settings.ShowScrollBars;
        var savedGlass = settings.MicaEffect;
        var savedGlassBorders = settings.ShowGlassCardBorders;
        var savedGlassStyle = settings.GlassStyle;
        var savedGlassOpacity = settings.GlassOpacityPercent;
        var savedGlassBlur = settings.GlassBackgroundBlur;
        try
        {
            // 预设初始状态：关闭 Mica、开启卡片边框、Aero 玻璃样式、关闭背景模糊
            settings.MicaEffect = false;
            settings.ShowGlassCardBorders = true;
            settings.GlassStyle = "aero";
            settings.GlassBackgroundBlur = false;
            page = "personalization";
            await RenderAsync();
            // 查找"显示滚动条"和"Mica 效果"两个开关
            var toggle = AppearanceElements(PageBody)
                .OfType<ToggleSwitch>()
                .Single(t => t.Tag?.ToString() == "show-scrollbars");
            var glassToggle = AppearanceElements(PageBody)
                .OfType<ToggleSwitch>()
                .Single(t => t.Tag?.ToString() == "mica-effect");
            // 验证滚动条开关和玻璃效果开关位于控件卡片的同一行（不同列）
            check(
                PageBody
                    .Children.OfType<Border>()
                    .Any(card =>
                        card.Child is StackPanel panel
                        && panel.Children.FirstOrDefault() is Grid row
                        && row.Children.Contains(toggle)
                        && row.Children.Contains(glassToggle)
                        && Grid.GetColumn(toggle) != Grid.GetColumn(glassToggle)
                    ),
                "scrollbar and liquid glass switches share the first row in the controls card"
            );
            // 查找"显示玻璃卡片边框"开关和玻璃选项 Expander 面板
            var borderToggle = AppearanceElements(PageBody)
                .OfType<ToggleSwitch>()
                .Single(t => t.Tag?.ToString() == "show-glass-card-borders");
            var glassOptions = AppearanceElements(PageBody).OfType<Expander>().Single();
            var glassStyle = AppearanceElements((StackPanel)glassOptions.Content)
                .OfType<ComboBox>().Single();
            // 玻璃效果关闭时，选项面板应处于隐藏状态
            check(
                glassOptions.Visibility == Visibility.Collapsed,
                "glass options are hidden with glass off"
            );
            // 开启玻璃效果，验证选项面板显示且保留之前选择的样式（Aero 对应索引 1）
            glassToggle.IsOn = true;
            check(
                glassOptions.Visibility == Visibility.Visible && !glassOptions.IsExpanded
                    && glassStyle.SelectedIndex == 1,
                "enabling glass reveals the options and retains the chosen style"
            );
            // 展开选项面板，将玻璃透明度滑块设为 60%
            glassOptions.IsExpanded = true;
            var opacity = ((StackPanel)glassOptions.Content).Children.OfType<Slider>().Single();
            opacity.Value = 60;
            // 查找"背景模糊"开关，验证其默认关闭（保持透明无模糊行为）
            var blurToggle = AppearanceElements((StackPanel)glassOptions.Content)
                .OfType<ToggleSwitch>()
                .Single(t => t.Tag?.ToString() == "glass-background-blur");
            check(
                !blurToggle.IsOn && !settings.GlassBackgroundBlur,
                "background blur defaults off, keeping the clear-transparent behavior"
            );
            // 开启背景模糊，轮询等待设置持久化（最多 50 次 × 20ms = 1 秒）
            blurToggle.IsOn = true;
            for (
                var attempt = 0;
                attempt < 50 && !new Store(store.Root).Config.Settings.GlassBackgroundBlur;
                attempt++
            )
                await Task.Delay(20);
            // 验证预览卡片背景 Alpha = 153（255 × 0.6 ≈ 153），
            // 且模糊设置已独立持久化，不与透明度滑块共享值
            var preview = PageBody.Children.OfType<Border>().First();
            check(
                preview.Background is SolidColorBrush { Color.A: 153 }
                    && new Store(store.Root).Config.Settings.GlassBackgroundBlur,
                "background blur switches independently and does not share the opacity slider value"
            );
            // 关闭卡片边框，轮询等待持久化，验证边框立即隐藏
            borderToggle.IsOn = false;
            for (
                var attempt = 0;
                attempt < 50 && new Store(store.Root).Config.Settings.ShowGlassCardBorders;
                attempt++
            )
                await Task.Delay(20);
            var cardPreview = PageBody.Children.OfType<Border>().First();
            check(
                cardPreview.BorderBrush is SolidColorBrush { Color.A: 0 }
                    && !new Store(store.Root).Config.Settings.ShowGlassCardBorders,
                "the border toggle immediately hides existing card outlines and persists"
            );
            // 关闭玻璃效果，验证恢复普通边框（Alpha > 0）且边框偏好不丢失
            glassToggle.IsOn = false;
            check(
                glassOptions.Visibility == Visibility.Collapsed && !glassOptions.IsExpanded
                    && cardPreview.BorderBrush is SolidColorBrush { Color.A: > 0 }
                    && !settings.ShowGlassCardBorders,
                "disabling glass restores regular outlines without losing the border preference"
            );
            // 开启滚动条，轮询等待设置持久化
            toggle.IsOn = true;
            for (var i = 0; i < 50 && !new Store(store.Root).Config.Settings.ShowScrollBars; i++)
                await Task.Delay(20);
            PageViewport.UpdateLayout();
            check(
                new Store(store.Root).Config.Settings.ShowScrollBars,
                "scrollbar preference persists immediately"
            );
            // 在视觉树中查找垂直滚动条及其滑块（Thumb）
            var bar = ScrollVisuals(PageViewport)
                .OfType<ScrollBar>()
                .First(b => b.Orientation == Orientation.Vertical && b.Maximum > 0);
            var thumb = ScrollVisuals(bar).OfType<Thumb>().First(t => t.Name == "VerticalThumb");
            // 验证滚动条可见（Opacity=1）、可交互，且滑块宽度为 4 像素
            check(
                bar.Opacity == 1
                    && bar.IsHitTestVisible
                    && thumb.ActualWidth == 4
                    && thumb.ActualHeight > 0,
                $"enabled scrollbars have a usable four-pixel thumb (opacity={bar.Opacity}, hit={bar.IsHitTestVisible}, width={thumb.ActualWidth}, height={thumb.ActualHeight}, bar={bar.ActualWidth}x{bar.ActualHeight})"
            );
            // 验证滑块颜色为中性灰 (136, 136, 136)
            check(
                thumb.Background is SolidColorBrush brush
                    && brush.Color.R == 136
                    && brush.Color.G == 136
                    && brush.Color.B == 136,
                "scrollbar thumb stays neutral gray"
            );
            // 关闭滚动条，向下滚动页面，验证滚动条隐藏后页面滚动功能仍正常
            toggle.IsOn = false;
            PageViewport.ChangeView(null, Math.Min(120, PageViewport.ScrollableHeight), null, true);
            await Task.Delay(100);
            check(
                bar.Opacity == 0 && !bar.IsHitTestVisible && PageViewport.VerticalOffset > 0,
                "hiding scrollbar chrome preserves page scrolling"
            );
        }
        finally
        {
            // 恢复所有原始设置，重新应用主题和个性化，并回到原页面
            settings.ShowScrollBars = savedSetting;
            settings.MicaEffect = savedGlass;
            settings.ShowGlassCardBorders = savedGlassBorders;
            settings.GlassStyle = savedGlassStyle;
            settings.GlassOpacityPercent = savedGlassOpacity;
            settings.GlassBackgroundBlur = savedGlassBlur;
            await store.Save();
            ApplyTheme();
            ApplyPersonalization();
            page = savedPage;
            await RenderAsync();
        }
    }

    /// <summary>
    /// 递归遍历视觉树，从指定根节点开始依次返回所有视觉元素（含根节点自身）。
    /// </summary>
    /// <param name="root">视觉树的起始节点。</param>
    /// <returns>包含根节点及其所有后代的枚举序列。</returns>
    static IEnumerable<DependencyObject> ScrollVisuals(DependencyObject root)
    {
        yield return root;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in ScrollVisuals(VisualTreeHelper.GetChild(root, i)))
                yield return child;
    }
}