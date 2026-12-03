// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（partial）：社区资源筛选抽屉部分。提供从窗口右侧滑出的筛选面板，用于在社区资源页面（Mod、资源包等）中组合多个筛选条件以缩小资源范围。抽
// 屉支持
// Escape  键、遮罩点击、关闭按钮三种关闭方式，并在关闭后将键盘焦点归还给打开抽屉的按钮。
//
// Main  window  (partial):  the  Community  Filter  Drawer  part.  Provides  a 
// filter  panel  that  slides  out  from  the  right  side  of  the  window, 
// used  on  community  resource  pages  (Mods,  resource  packs,  etc.)  to 
// combine  multiple  filter  conditions  to  narrow  down  the  resource 
// scope.  The  drawer  supports  three  ways  to  close  (the  Escape  key, 
// clicking  the  scrim,  and  the  close  button),  and  returns  keyboard 
// focus  to  the  button  that  opened  the  drawer  after  closing.
// ============================================================================

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace CMCLauncher.WinUI;

/// <summary>
/// 主窗口（partial）：社区资源筛选抽屉（Community Filter Drawer）部分。
/// 提供从窗口右侧滑出的筛选面板，用于在社区资源页面（Mod、资源包等）
/// 中组合多个筛选条件以缩小资源范围。
/// 抽屉支持 Escape 键、遮罩点击、关闭按钮三种关闭方式，
/// 并在关闭后将键盘焦点归还给打开抽屉的按钮。
/// Main window (partial): the Community Filter Drawer part.
/// Provides a filter panel that slides out from the right side of the window, used on community
/// resource pages (Mods, resource packs, etc.) to combine multiple filter conditions to narrow
/// down the resource scope.
/// The drawer supports three ways to close: the Escape key, clicking the scrim, and the close button,
/// and returns keyboard focus to the button that opened the drawer after closing.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>应用筛选条件的异步回调（由打开抽屉的资源页面提供）。</summary>
    /// <summary>Async callback that applies the filter conditions (provided by the resource page that opened the drawer).</summary>
    Func<Task>? applyCommunityFilters;
    /// <summary>重置筛选条件的回调（由打开抽屉的资源页面提供）。</summary>
    /// <summary>Callback that resets the filter conditions (provided by the resource page that opened the drawer).</summary>
    System.Action? resetCommunityFilters;
    /// <summary>打开抽屉的按钮，抽屉关闭后焦点归还给它。</summary>
    /// <summary>The button that opened the drawer; focus is returned to it after the drawer closes.</summary>
    Button? communityFilterReturnFocus;
    /// <summary>
    /// 打开抽屉时的渲染代次（renderVersion 快照）。
    /// 应用筛选前校验代次是否变化，防止页面已切换后仍应用过期条件。
    /// The render generation (renderVersion snapshot) when the drawer was opened.
    /// The generation is validated before applying filters to prevent applying stale conditions
    /// after the page has already switched.
    /// </summary>
    int communityFilterGeneration;
    /// <summary>
    /// 是否请求关闭抽屉。
    /// 为 true 时允许 PaneClosing 事件完成（不取消），
    /// 防止 SplitView 的"轻关闭"（点击面板外部自动关闭）行为干扰。
    /// Whether a drawer close has been requested.
    /// When true, the PaneClosing event is allowed to complete (not canceled),
    /// preventing interference from the SplitView "light dismiss" (auto-close when clicking outside the pane) behavior.
    /// </summary>
    bool communityFilterCloseRequested;

    /// <summary>
    /// 初始化社区筛选抽屉的交互行为：
    /// Escape 键关闭、遮罩点击关闭、面板外部点击关闭、
    /// 打开时自动聚焦关闭按钮、关闭时同步遮罩可见性。
    /// Initializes the interaction behavior of the community filter drawer:
    /// close via the Escape key, close via scrim click, close via click outside the pane,
    /// auto-focus the close button when opened, and sync the scrim visibility when closed.
    /// </summary>
    void InitializeCommunityFilterDrawer()
    {
        // 注册 Escape 键盘加速器，作用域限定在抽屉内
        // 初始禁用，仅在抽屉打开时启用
        // Registers the Escape keyboard accelerator, scoped to the drawer.
        // Initially disabled; enabled only while the drawer is open.
        var escape = new KeyboardAccelerator
        {
            Key = Windows.System.VirtualKey.Escape,
            ScopeOwner = CommunityFilterDrawer,
            IsEnabled = false,
        };
        // Escape 按下时关闭抽屉并标记事件已处理
        // When Escape is pressed, closes the drawer and marks the event as handled.
        escape.Invoked += (_, args) =>
        {
            CloseCommunityFilterDrawer();
            args.Handled = true;
        };
        CommunityFilterDrawer.KeyboardAccelerators.Add(escape);

        // 拦截 PaneClosing 事件：
        // 若非主动请求关闭（communityFilterCloseRequested 为 false），则取消关闭。
        // 这阻止了 SplitView 默认的"点击面板外部自动关闭"行为，
        // 确保只能通过遮罩点击、Escape 或关闭按钮显式关闭
        // Intercepts the PaneClosing event:
        // if the close was not actively requested (communityFilterCloseRequested is false), the close is canceled.
        // This prevents the SplitView default "auto-close when clicking outside the pane" behavior,
        // ensuring the drawer can only be closed explicitly via scrim click, Escape, or the close button.
        CommunityFilterDrawer.PaneClosing += (_, args) =>
            args.Cancel = !communityFilterCloseRequested;

        // 在内容根节点上添加指针按下处理器（tunneling 阶段，true）：
        // 点击抽屉面板以外的区域时关闭抽屉
        // Adds a pointer-pressed handler on the content root (tunneling phase, true):
        // closes the drawer when clicking an area outside the drawer pane.
        ModpackDropRoot.AddHandler(
            UIElement.PointerPressedEvent,
            new PointerEventHandler(
                (_, args) =>
                {
                    // 抽屉未打开时无需处理
                    // No handling needed when the drawer is not open.
                    if (!CommunityFilterDrawer.IsPaneOpen)
                        return;
                    // 获取点击位置在抽屉坐标系中的坐标
                    // Gets the click position in the drawer's coordinate system.
                    var point = args.GetCurrentPoint(CommunityFilterDrawer).Position;
                    // 判断点击是否落在面板区域之外：
                    // Y < 0 表示点击在抽屉上方（抽屉从右侧滑出，覆盖整个高度时不应出现，
                    // 但窗口重排时可能），X 小于"总宽度 - 面板宽度"表示点击在面板左侧
                    // Determines whether the click falls outside the pane area:
                    // Y < 0 means the click is above the drawer (should not occur when the drawer slides out from the right
                    // and covers the full height, but may happen during window re-layout);
                    // X less than "total width - pane width" means the click is to the left of the pane.
                    if (
                        point.Y < 0
                        || point.X
                            < CommunityFilterDrawer.ActualWidth
                                - CommunityFilterDrawer.OpenPaneLength
                    )
                        CloseCommunityFilterDrawer();
                }
            ),
            true
        );

        // 监听面板打开状态变化，同步遮罩可见性和 Escape 键可用性
        // Monitors the pane open-state changes to sync the scrim visibility and the Escape key availability.
        CommunityFilterDrawer.RegisterPropertyChangedCallback(
            SplitView.IsPaneOpenProperty,
            (_, _) =>
            {
                // 抽屉打开时显示半透明遮罩，关闭时隐藏
                // Shows the semi-transparent scrim when the drawer is open; hides it when closed.
                CommunityFilterScrim.Visibility = CommunityFilterDrawer.IsPaneOpen
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                // 仅抽屉打开时启用 Escape 关闭
                // Enables Escape-to-close only while the drawer is open.
                escape.IsEnabled = CommunityFilterDrawer.IsPaneOpen;
            }
        );

        // 抽屉打开后将焦点移到关闭按钮，
        // 使 Escape/Tab 导航从抽屉内部开始
        // After the drawer opens, moves focus to the close button,
        // so that Escape/Tab navigation starts from inside the drawer.
        CommunityFilterDrawer.PaneOpened += (_, _) =>
        {
            if (CommunityFilterDrawer.IsPaneOpen)
                CommunityFilterCloseButton.Focus(FocusState.Programmatic);
        };

        // 备用 Escape 处理：KeyboardAccelerator 在某些焦点场景下可能不触发，
        // 通过 KeyDown 事件兜底
        // Fallback Escape handling: the KeyboardAccelerator may not fire in some focus scenarios,
        // so the KeyDown event serves as a safety net.
        CommunityFilterDrawer.KeyDown += (_, args) =>
        {
            if (args.Key != Windows.System.VirtualKey.Escape || !CommunityFilterDrawer.IsPaneOpen)
                return;
            CloseCommunityFilterDrawer();
            args.Handled = true;
        };
    }

    /// <summary>
    /// 打开社区筛选抽屉。
    /// 由资源页面调用，传入筛选控件内容、打开按钮、应用和重置回调。
    /// Opens the community filter drawer.
    /// Called by a resource page, passing in the filter control content, the opener button,
    /// and the apply and reset callbacks.
    /// </summary>
    /// <param name="content">筛选控件内容（由资源页面构建的 UI 元素）。</param>
    /// <param name="content">The filter control content (UI elements built by the resource page).</param>
    /// <param name="opener">打开抽屉的按钮，关闭后焦点归还给它。</param>
    /// <param name="opener">The button that opened the drawer; focus is returned to it after closing.</param>
    /// <param name="apply">应用筛选条件的异步回调。</param>
    /// <param name="apply">Async callback that applies the filter conditions.</param>
    /// <param name="reset">重置筛选条件的回调。</param>
    /// <param name="reset">Callback that resets the filter conditions.</param>
    void OpenCommunityFilterDrawer(
        UIElement content,
        Button opener,
        Func<Task> apply,
        System.Action reset
    )
    {
        // 关闭任务抽屉，避免两个抽屉同时打开
        // Closes the task drawer to avoid two drawers being open at the same time.
        TaskDrawer.IsPaneOpen = false;

        // 保存回调和焦点归还目标
        // Saves the callbacks and the focus-return target.
        applyCommunityFilters = apply;
        resetCommunityFilters = reset;
        communityFilterReturnFocus = opener;
        // 记录当前渲染代次，用于应用筛选前校验页面是否已切换
        // Records the current render generation, used to verify the page has not switched before applying filters.
        communityFilterGeneration = renderVersion;

        // 设置抽屉内容并重置滚动位置到顶部
        // Sets the drawer content and resets the scroll position to the top.
        CommunityFilterDrawerBody.Content = content;
        CommunityFilterDrawerScroll.ChangeView(null, 0, null, true);

        // 显示底部操作栏（重置/应用按钮）
        // Shows the bottom action bar (reset/apply buttons).
        CommunityFilterDrawerFooter.Visibility = Visibility.Visible;

        // 设置本地化文本
        // Sets the localized text.
        CommunityFilterDrawerTitle.Text = Ui("More filters");
        CommunityFilterDrawerHint.Text = Ui("Combine filters to narrow down resources.");
        CommunityFilterResetButton.Content = Ui("Reset");
        CommunityFilterApplyButton.Content = Ui("Apply filters");
        ToolTipService.SetToolTip(CommunityFilterCloseButton, Ui("Close filters"));
        // 设置无障碍名称，供屏幕阅读器使用
        // Sets the automation name for screen readers.
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
            CommunityFilterCloseButton,
            Ui("Close filters")
        );

        // 根据字体大小设置抽屉宽度
        // Sets the drawer width based on the font size.
        UpdateCommunityFilterDrawerWidth();

        // 重置关闭请求标志，打开抽屉
        // Resets the close-requested flag and opens the drawer.
        communityFilterCloseRequested = false;
        CommunityFilterDrawer.IsPaneOpen = true;

        // 应用个性化设置（主题、字体等）
        // Applies personalization settings (theme, font, etc.).
        ApplyPersonalization();
    }

    /// <summary>
    /// 根据用户设置的 UI 字体大小调整抽屉宽度。
    /// 基准字体 14px 对应基准宽度 540px，字体越大抽屉越宽，
    /// 但不超过窗口内容宽度减去 24px 边距。
    /// Adjusts the drawer width based on the user's UI font size setting.
    /// The base font of 14px corresponds to the base width of 540px; a larger font makes the drawer wider,
    /// but it does not exceed the window content width minus a 24px margin.
    /// </summary>
    void UpdateCommunityFilterDrawerWidth()
    {
        var size = store.Config.Settings.UiFontSize;
        // 计算缩放比例：字体大小限制在 14~22 范围内，除以基准 14
        // 字体值无效（非有限数）时使用比例 1
        // Computes the scale: the font size is clamped to the 14–22 range and divided by the base 14.
        // A scale of 1 is used when the font value is invalid (not a finite number).
        var scale = double.IsFinite(size) ? Math.Clamp(size, 14, 22) / 14 : 1;
        // 抽屉宽度 = min(540 × 缩放比例（最小 1）, 窗口内容宽度 - 24)
        // Drawer width = min(540 × scale (minimum 1), window content width - 24).
        CommunityFilterDrawer.OpenPaneLength = Math.Min(
            540 * Math.Max(1, scale),
            Math.Max(0, ((FrameworkElement)Content).ActualWidth - 24)
        );
    }

    // 用自己的遮罩、关闭键和 Escape 关闭，避免 Overlay 在窗口重排时误触发轻关闭。
    // Uses its own scrim, close key, and Escape to close, avoiding the Overlay accidentally triggering light dismiss during window re-layout.
    /// <summary>
    /// 关闭社区筛选抽屉。
    /// 设置关闭请求标志以通过 PaneClosing 拦截，
    /// 然后关闭面板。
    /// Closes the community filter drawer.
    /// Sets the close-requested flag to pass the PaneClosing interception,
    /// then closes the pane.
    /// </summary>
    void CloseCommunityFilterDrawer()
    {
        communityFilterCloseRequested = true;
        CommunityFilterDrawer.IsPaneOpen = false;
    }

    // 导航时释放旧页面的控件和回调，避免在其他资源页应用过期条件。
    // Releases the old page's controls and callbacks during navigation, avoiding applying stale conditions on other resource pages.
    /// <summary>
    /// 清除社区筛选抽屉的所有状态。
    /// 在页面导航时调用，释放旧页面的控件引用和回调，
    /// 防止在新页面上误应用过期页面的筛选条件。
    /// Clears all state of the community filter drawer.
    /// Called during page navigation to release the old page's control references and callbacks,
    /// preventing stale filter conditions from the old page from being mistakenly applied on the new page.
    /// </summary>
    void ClearCommunityFilterDrawer()
    {
        communityFilterReturnFocus = null;
        CloseCommunityFilterDrawer();
        CommunityFilterDrawerBody.Content = null;
        applyCommunityFilters = null;
        resetCommunityFilters = null;
    }

    /// <summary>关闭按钮点击事件：关闭抽屉。</summary>
    /// <summary>Close button click event: closes the drawer.</summary>
    void CommunityFilterClose_Click(object sender, RoutedEventArgs args) =>
        CloseCommunityFilterDrawer();

    /// <summary>遮罩点击事件：关闭抽屉。</summary>
    /// <summary>Scrim tap event: closes the drawer.</summary>
    void CommunityFilterScrim_Tapped(object sender, TappedRoutedEventArgs args)
    {
        args.Handled = true;
        CloseCommunityFilterDrawer();
    }

    /// <summary>
    /// 抽屉关闭完成事件：
    /// 若没有其他抽屉打开且原打开按钮仍已加载，
    /// 将键盘焦点归还给该按钮（无障碍最佳实践）。
    /// Drawer closed event:
    /// if no other drawer is open and the original opener button is still loaded,
    /// returns keyboard focus to that button (accessibility best practice).
    /// </summary>
    void CommunityFilterDrawer_Closed(object sender, object args)
    {
        if (
            !CommunityFilterDrawer.IsPaneOpen
            && !TaskDrawer.IsPaneOpen
            && communityFilterReturnFocus is { IsLoaded: true } opener
        )
            opener.Focus(FocusState.Programmatic);
    }

    /// <summary>重置按钮点击事件：调用资源页面提供的重置回调。</summary>
    /// <summary>Reset button click event: invokes the reset callback provided by the resource page.</summary>
    void CommunityFilterReset_Click(object sender, RoutedEventArgs args) =>
        resetCommunityFilters?.Invoke();

    /// <summary>
    /// 应用按钮点击事件：
    /// 校验渲染代次未变化（页面未切换）后，
    /// 禁用按钮、关闭抽屉、执行应用回调。
    /// 应用失败时显示错误提示。
    /// Apply button click event:
    /// after verifying the render generation has not changed (the page has not switched),
    /// disables the button, closes the drawer, and executes the apply callback.
    /// Shows an error message when applying fails.
    /// </summary>
    async void CommunityFilterApply_Click(object sender, RoutedEventArgs args)
    {
        // 回调不存在或页面已切换（代次不匹配）时不执行，
        // 防止在错误的页面上应用过期筛选条件
        // Does not execute when the callback does not exist or the page has switched (generation mismatch),
        // preventing stale filter conditions from being applied on the wrong page.
        if (applyCommunityFilters is not { } apply || communityFilterGeneration != renderVersion)
            return;

        // 禁用按钮防止重复点击
        // Disables the button to prevent repeated clicks.
        CommunityFilterApplyButton.IsEnabled = false;
        CloseCommunityFilterDrawer();
        try
        {
            await apply();
        }
        catch (Exception ex)
        {
            // 应用失败时显示错误对话框
            // Shows an error dialog when applying fails.
            await Error(ex);
        }
        finally
        {
            // 无论成功失败都恢复按钮可用
            // Restores the button to enabled regardless of success or failure.
            CommunityFilterApplyButton.IsEnabled = true;
        }
    }
}