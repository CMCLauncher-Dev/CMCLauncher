// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口扩展（partial）：提供代理（网络）设置页面的自动化验证方法。本文件验证设置页中代理输入组、游戏下载源、代理模式以及高级网络设置（密码、主机绕
// 过规则）的布局与交互行为。
//
// Main  window  (partial):  provides  automated  verification  methods  for 
// the  proxy  (network)  settings  page.  Verifies  the  layout  and 
// interaction  behavior  of  the  proxy  input  group,  game  download 
// source,  proxy  mode,  and  advanced  network  settings  (password,  host 
// bypass  rules).
// ============================================================================

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CMCLauncher.WinUI;

/// <summary>
/// 主窗口扩展（partial）：提供代理（网络）设置页面的自动化验证方法。
/// 本文件验证设置页中代理输入组、游戏下载源、代理模式以及
/// 高级网络设置（密码、主机绕过规则）的布局与交互行为。
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>
    /// 验证代理设置页面的布局与控件状态，覆盖以下场景：
    /// - 空代理校验提示不占用代理与更新设置之间的行
    /// - 游戏下载源提供镜像、自动回退和官方三种优先级
    /// - 代理输入组不预留空的校验高度
    /// - 代理模式提供系统、直连和手动三种选项，且地址框状态与之匹配
    /// - 高级代理设置包含密码输入和主机绕过规则
    /// </summary>
    /// <param name="check">断言回调，接收验证结果（是否通过）和描述信息。</param>
    /// <param name="directory">截图输出目录。</param>
    async Task VerifyProxySettings(Action<bool, string> check, string directory)
    {
        // 保存当前页面，切换到设置页并渲染
        var previous = page;
        page = "settings";
        await RenderAsync();
        ((FrameworkElement)Content).UpdateLayout();
        // 查找代理输入组（包含地址输入框和校验提示）
        var field = Descendants(PageBody)
            .OfType<StackPanel>()
            .Single(p => p.Tag?.ToString() == "proxy-input-group");
        // 验证代理输入组仅含 2 个子元素，且校验提示（第二个子元素）处于隐藏状态，
        // 即空代理校验不占用代理与更新设置之间的行
        check(
            field.Children.Count == 2
                && field.Children[1] is TextBlock { Visibility: Visibility.Collapsed },
            "empty proxy validation does not occupy a row between proxy and update settings"
        );
        // 获取代理地址输入框和游戏下载源下拉框
        var address = (TextBox)field.Children[0];
        var source = Descendants(PageBody)
            .OfType<ComboBox>()
            .Single(c => c.Tag?.ToString() == "game-download-source");
        // 验证游戏下载源提供 3 个选项（镜像、自动回退、官方）且已有选中项
        check(
            source.Items.Count == 3 && source.SelectedIndex >= 0,
            "game download source offers mirror, automatic fallback and official priorities"
        );
        // 验证代理输入组高度不超过地址框高度 + 5px，即不预留空的校验高度
        check(
            field.ActualHeight <= address.ActualHeight + 5,
            "proxy input group has no reserved empty validation height"
        );
        // 获取代理模式下拉框
        var modes = Descendants(PageBody)
            .OfType<ComboBox>()
            .Single(c => c.Tag?.ToString() == "proxy-mode");
        // 验证代理模式提供 3 个选项（系统、直连、手动），
        // 且地址框仅在手动模式（索引 2）下可用
        check(
            modes.Items.Count == 3 && address.IsEnabled == (modes.SelectedIndex == 2),
            "proxy mode offers system, direct and manual choices with matching address state"
        );
        // 滚动到代理输入组可见位置，等待布局稳定后截图
        field.StartBringIntoView();
        await Task.Delay(250);
        await Capture(Path.Combine(directory, "proxy-settings.png"));
        // 查找并展开"高级网络设置"面板
        var advanced = Descendants(PageBody)
            .OfType<Expander>()
            .Single(e => e.Tag?.ToString() == "advanced-network-settings");
        advanced.IsExpanded = true;
        await Task.Delay(150);
        // 验证高级设置包含密码输入框（PasswordBox）和可换行的主机绕过规则输入框
        check(
            Descendants(advanced).OfType<PasswordBox>().Any()
                && Descendants(advanced).OfType<TextBox>().Any(t => t.AcceptsReturn),
            "advanced proxy settings include password entry and host bypass rules"
        );
        // 恢复原页面并重新渲染
        page = previous;
        await RenderAsync();
    }
}