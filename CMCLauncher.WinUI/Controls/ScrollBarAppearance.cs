// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 滚动条外观控制器：通过附加属性（Attached 
// Property）统一管理所有滚动条的显示/隐藏，用于实现"悬停时才显示滚动条"的交互效果——默认隐藏滚动条，鼠标悬停到可滚动区域时显示，离开后隐藏。使
// 用弱引用（WeakReference）持有
// ScrollBar，避免阻止已回收的列表项被垃圾回收。
//
// Scrollbar  appearance  controller:  uniformly  manages  the  show/hide  of 
// all  scrollbars  via  an  attached  property,  implementing  the  "show 
// scrollbar  only  on  hover"  interaction  —  scrollbars  are  hidden  by 
// default,  shown  when  the  mouse  hovers  over  a  scrollable  area,  and 
// hidden  when  the  mouse  leaves.  Holds  ScrollBars  via  weak  references 
// to  avoid  preventing  garbage  collection  of  recycled  list  items.
// ============================================================================

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace CMCLauncher.WinUI;

/// <summary>
/// 滚动条外观控制器：通过附加属性（Attached Property）统一管理所有滚动条的显示/隐藏。
/// 用于实现"悬停时才显示滚动条"的交互效果——默认隐藏滚动条，
/// 鼠标悬停到可滚动区域时显示，离开后隐藏。
/// Scrollbar appearance controller: uniformly manages the show/hide of all scrollbars via an attached property.
/// Used to implement the "show scrollbar only on hover" interaction effect — scrollbars are hidden by default,
/// shown when the mouse hovers over a scrollable area, and hidden when the mouse leaves.
///
/// 工作原理：
/// How it works:
/// 1. 在 ScrollBar 的隐式样式（Implicit Style）中设置 <c>ScrollBarAppearance.Attach="True"</c>，
///    使模板创建的每个 ScrollBar 自动注册到本类。
/// 1. Set <c>ScrollBarAppearance.Attach="True"</c> in the ScrollBar's implicit style,
///    so that each ScrollBar created by the template automatically registers with this class.
/// 2. 外部代码（如 MainWindow）通过设置 <see cref="Show"/> 属性控制所有已注册滚动条的可见性。
/// 2. External code (e.g. MainWindow) controls the visibility of all registered scrollbars by setting the <see cref="Show"/> property.
/// 3. 使用弱引用（WeakReference）持有 ScrollBar，避免阻止已回收的列表项被垃圾回收。
/// 3. Holds ScrollBars via weak references (WeakReference) to avoid preventing garbage collection of recycled list items.
/// </summary>
public sealed class ScrollBarAppearance : DependencyObject
{
    /// <summary>
    /// 已注册滚动条的弱引用列表。
    /// 使用弱引用而非强引用，确保当 ScrollBar 被回收（如虚拟化的列表项滚出可视区域）时，
    /// 不会因本列表持有引用而阻止垃圾回收。
    /// List of weak references to registered scrollbars.
    /// Uses weak references instead of strong references to ensure that when a ScrollBar is collected
    /// (e.g. a virtualized list item scrolls out of the visible area), this list does not hold a reference
    /// that would prevent garbage collection.
    /// </summary>
    static readonly List<WeakReference<ScrollBar>> Bars = [];

    /// <summary>当前滚动条是否应显示（true=显示，false=隐藏）。</summary>
    /// <summary>Whether the scrollbars should currently be shown (true = show, false = hide).</summary>
    static bool show;

    /// <summary>
    /// 附加属性：Attach。
    /// 在 ScrollBar 的隐式样式中设置为 true 时，该 ScrollBar 自动注册到本类。
    /// 属性变更时触发 <see cref="Attached"/> 回调。
    /// Attached property: Attach.
    /// When set to true in the ScrollBar's implicit style, the ScrollBar automatically registers with this class.
    /// The <see cref="Attached"/> callback is triggered when the property changes.
    /// </summary>
    public static readonly DependencyProperty AttachProperty = DependencyProperty.RegisterAttached(
        "Attach",
        typeof(bool),
        typeof(ScrollBarAppearance),
        new PropertyMetadata(false, Attached)
    );

    /// <summary>获取目标元素上的 Attach 附加属性值。</summary>
    /// <summary>Gets the value of the Attach attached property on the target element.</summary>
    public static bool GetAttach(DependencyObject target) => (bool)target.GetValue(AttachProperty);

    /// <summary>设置目标元素上的 Attach 附加属性值（设为 true 时注册该 ScrollBar）。</summary>
    /// <summary>Sets the value of the Attach attached property on the target element (registers the ScrollBar when set to true).</summary>
    public static void SetAttach(DependencyObject target, bool value) =>
        target.SetValue(AttachProperty, value);

    /// <summary>
    /// 控制所有已注册滚动条的显示/隐藏。
    /// 设为 true 时所有滚动条可见且可交互，设为 false 时所有滚动条透明且不可交互。
    /// 设置时同时清理已失效的弱引用（目标已被回收的条目）。
    /// Controls the show/hide of all registered scrollbars.
    /// When set to true, all scrollbars are visible and interactive; when set to false, all scrollbars are transparent and non-interactive.
    /// Also cleans up stale weak references (entries whose targets have been collected) when set.
    /// </summary>
    public static bool Show
    {
        get => show;
        set
        {
            show = value;
            // 倒序遍历：遍历时可能移除元素，倒序避免索引错乱
            // Iterates in reverse: elements may be removed during iteration, and reverse order avoids index misalignment.
            for (var i = Bars.Count - 1; i >= 0; i--)
            {
                if (Bars[i].TryGetTarget(out var bar))
                    Apply(bar);
                else
                    // 弱引用目标已被回收，移除该条目
                    // The weak reference target has been collected; removes the entry.
                    Bars.RemoveAt(i);
            }
        }
    }

    /// <summary>
    /// Attach 附加属性变更回调。
    /// 当 ScrollBar 的 Attach 属性设为 true 时，将该 ScrollBar 注册到列表并立即应用当前显示状态。
    /// 若 ScrollBar 已注册则仅重新应用状态（避免重复注册）。
    /// Attach attached property change callback.
    /// When a ScrollBar's Attach property is set to true, the ScrollBar is registered in the list
    /// and the current show state is applied immediately.
    /// If the ScrollBar is already registered, only the state is re-applied (avoiding duplicate registration).
    /// </summary>
    /// <param name="target">属性变更的目标元素（应为 ScrollBar）。</param>
    /// <param name="target">The target element of the property change (should be a ScrollBar).</param>
    /// <param name="args">属性变更参数，NewValue 为 true 时触发注册。</param>
    /// <param name="args">Property change arguments; registration is triggered when NewValue is true.</param>
    static void Attached(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        // 仅处理 ScrollBar 类型且新值为 true 的情况
        // Only handles the case where the target is a ScrollBar and the new value is true.
        if (target is not ScrollBar bar || args.NewValue is not true)
            return;

        // 倒序遍历已注册列表：
        // - 清理已失效的弱引用
        // - 检查是否已注册（防止重复添加）
        // Iterates the registered list in reverse:
        // - cleans up stale weak references
        // - checks whether already registered (prevents duplicate addition)
        for (var i = Bars.Count - 1; i >= 0; i--)
        {
            if (!Bars[i].TryGetTarget(out var existing))
                // 弱引用目标已被回收，移除
                // The weak reference target has been collected; removes it.
                Bars.RemoveAt(i);
            else if (ReferenceEquals(existing, bar))
            {
                // 已注册，仅重新应用当前显示状态后返回
                // Already registered; only re-applies the current show state and returns.
                Apply(bar);
                return;
            }
        }

        // 未注册，添加到列表并立即应用当前显示状态
        // Not registered; adds to the list and immediately applies the current show state.
        Bars.Add(new(bar));
        Apply(bar);
    }

    /// <summary>
    /// 对单个滚动条应用当前显示状态。
    /// 显示时：不透明度 1（完全可见）且可接收指针交互。
    /// 隐藏时：不透明度 0（完全透明）且不可接收指针交互（防止透明滚动条拦截点击）。
    /// Applies the current show state to a single scrollbar.
    /// When shown: opacity 1 (fully visible) and able to receive pointer interaction.
    /// When hidden: opacity 0 (fully transparent) and unable to receive pointer interaction
    /// (prevents a transparent scrollbar from intercepting clicks).
    /// </summary>
    /// <param name="bar">要应用状态的滚动条。</param>
    /// <param name="bar">The scrollbar to apply the state to.</param>
    static void Apply(ScrollBar bar)
    {
        bar.Opacity = show ? 1 : 0;
        bar.IsHitTestVisible = show;
    }
}