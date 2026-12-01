using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace CMCLauncher.WinUI;

/// <summary>
/// 滚动条外观控制器：通过附加属性（Attached Property）统一管理所有滚动条的显示/隐藏。
/// 用于实现"悬停时才显示滚动条"的交互效果——默认隐藏滚动条，
/// 鼠标悬停到可滚动区域时显示，离开后隐藏。
///
/// 工作原理：
/// 1. 在 ScrollBar 的隐式样式（Implicit Style）中设置 <c>ScrollBarAppearance.Attach="True"</c>，
///    使模板创建的每个 ScrollBar 自动注册到本类。
/// 2. 外部代码（如 MainWindow）通过设置 <see cref="Show"/> 属性控制所有已注册滚动条的可见性。
/// 3. 使用弱引用（WeakReference）持有 ScrollBar，避免阻止已回收的列表项被垃圾回收。
/// </summary>
public sealed class ScrollBarAppearance : DependencyObject
{
    /// <summary>
    /// 已注册滚动条的弱引用列表。
    /// 使用弱引用而非强引用，确保当 ScrollBar 被回收（如虚拟化的列表项滚出可视区域）时，
    /// 不会因本列表持有引用而阻止垃圾回收。
    /// </summary>
    static readonly List<WeakReference<ScrollBar>> Bars = [];

    /// <summary>当前滚动条是否应显示（true=显示，false=隐藏）。</summary>
    static bool show;

    /// <summary>
    /// 附加属性：Attach。
    /// 在 ScrollBar 的隐式样式中设置为 true 时，该 ScrollBar 自动注册到本类。
    /// 属性变更时触发 <see cref="Attached"/> 回调。
    /// </summary>
    public static readonly DependencyProperty AttachProperty = DependencyProperty.RegisterAttached(
        "Attach",
        typeof(bool),
        typeof(ScrollBarAppearance),
        new PropertyMetadata(false, Attached)
    );

    /// <summary>获取目标元素上的 Attach 附加属性值。</summary>
    public static bool GetAttach(DependencyObject target) => (bool)target.GetValue(AttachProperty);

    /// <summary>设置目标元素上的 Attach 附加属性值（设为 true 时注册该 ScrollBar）。</summary>
    public static void SetAttach(DependencyObject target, bool value) =>
        target.SetValue(AttachProperty, value);

    /// <summary>
    /// 控制所有已注册滚动条的显示/隐藏。
    /// 设为 true 时所有滚动条可见且可交互，设为 false 时所有滚动条透明且不可交互。
    /// 设置时同时清理已失效的弱引用（目标已被回收的条目）。
    /// </summary>
    public static bool Show
    {
        get => show;
        set
        {
            show = value;
            // 倒序遍历：遍历时可能移除元素，倒序避免索引错乱
            for (var i = Bars.Count - 1; i >= 0; i--)
            {
                if (Bars[i].TryGetTarget(out var bar))
                    Apply(bar);
                else
                    // 弱引用目标已被回收，移除该条目
                    Bars.RemoveAt(i);
            }
        }
    }

    /// <summary>
    /// Attach 附加属性变更回调。
    /// 当 ScrollBar 的 Attach 属性设为 true 时，将该 ScrollBar 注册到列表并立即应用当前显示状态。
    /// 若 ScrollBar 已注册则仅重新应用状态（避免重复注册）。
    /// </summary>
    /// <param name="target">属性变更的目标元素（应为 ScrollBar）。</param>
    /// <param name="args">属性变更参数，NewValue 为 true 时触发注册。</param>
    static void Attached(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        // 仅处理 ScrollBar 类型且新值为 true 的情况
        if (target is not ScrollBar bar || args.NewValue is not true)
            return;

        // 倒序遍历已注册列表：
        // - 清理已失效的弱引用
        // - 检查是否已注册（防止重复添加）
        for (var i = Bars.Count - 1; i >= 0; i--)
        {
            if (!Bars[i].TryGetTarget(out var existing))
                // 弱引用目标已被回收，移除
                Bars.RemoveAt(i);
            else if (ReferenceEquals(existing, bar))
            {
                // 已注册，仅重新应用当前显示状态后返回
                Apply(bar);
                return;
            }
        }

        // 未注册，添加到列表并立即应用当前显示状态
        Bars.Add(new(bar));
        Apply(bar);
    }

    /// <summary>
    /// 对单个滚动条应用当前显示状态。
    /// 显示时：不透明度 1（完全可见）且可接收指针交互。
    /// 隐藏时：不透明度 0（完全透明）且不可接收指针交互（防止透明滚动条拦截点击）。
    /// </summary>
    /// <param name="bar">要应用状态的滚动条。</param>
    static void Apply(ScrollBar bar)
    {
        bar.Opacity = show ? 1 : 0;
        bar.IsHitTestVisible = show;
    }
}
