// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（MainWindow）的部分类  ——  首页卡片编辑功能。负责首页卡片的拖拽排序、添加新卡片以及拖拽交互的完整生命周期管理。
//
// Partial  class  of  MainWindow  —  home  card  editing.  Responsible  for 
// drag-and-drop  reordering  of  home  cards,  adding  new  cards,  and  the 
// full  lifecycle  management  of  drag  interactions.
// ============================================================================

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace CMCLauncher.WinUI;

/// <summary>
/// 主窗口（MainWindow）的部分类 —— 首页卡片编辑功能。
/// 负责首页卡片的拖拽排序、添加新卡片以及拖拽交互的完整生命周期管理。
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>
    /// 首页卡片拖拽操作使用的自定义数据格式标识符，
    /// 用于在拖拽过程中区分"首页卡片拖拽"与其他类型的拖拽。
    /// </summary>
    const string HomeCardDragFormat = "CMCLauncher.HomeCard";

    /// <summary>首页"添加卡片"按钮引用（由 XAML 或渲染逻辑赋值）。</summary>
    Button? homeAddCardButton;

    /// <summary>当前正在被拖拽的卡片 ID，拖拽结束后清空。</summary>
    string? homeDraggedCardId;

    /// <summary>标记原生拖拽操作是否正在进行中，防止重复触发。</summary>
    bool homeNativeDragRunning,
        /// <summary>标记本次拖拽的 Drop 事件是否已被处理，防止重复处理。</summary>
        homeDropHandled;

    /// <summary>
    /// 判断给定的拖拽数据是否包含首页卡片拖拽格式。
    /// 同时检查 DataPackage 的 Contains 和 Properties 两种存储方式，
    /// 以兼容不同来源的拖拽数据。
    /// </summary>
    static bool IsHomeCardDrag(DataPackageView data) =>
        data.Contains(HomeCardDragFormat) || data.Properties.ContainsKey(HomeCardDragFormat);

    /// <summary>
    /// 准备首页卡片拖拽的数据包。
    /// 将卡片 ID 写入拖拽数据，并根据卡片是否已存在于首页
    /// 来设置操作类型为"移动"（Move）或"复制"（Copy）。
    /// </summary>
    /// <param name="data">拖拽操作的数据包。</param>
    /// <param name="id">被拖拽卡片的唯一标识。</param>
    void PrepareHomeCardDrag(DataPackage data, string id)
    {
        homeDraggedCardId = id;
        homeDropHandled = false;
        // 将卡片 ID 同时写入数据主体和属性字典，确保接收方能正确读取
        data.SetData(HomeCardDragFormat, id);
        data.Properties[HomeCardDragFormat] = id;
        // 已存在的卡片执行"移动"（改变位置），新卡片执行"复制"（添加到首页）
        data.RequestedOperation = store.Config.Settings.HomeCards.Any(c => c.Id == id)
            ? DataPackageOperation.Move
            : DataPackageOperation.Copy;
    }

    /// <summary>
    /// 创建首页卡片的拖拽手柄 UI 元素。
    /// 手柄是一个 32x32 的圆角边框，内含拖拽图标（FontIcon），
    /// 用户按住手柄即可拖动卡片。
    /// </summary>
    /// <param name="id">卡片 ID，用于标识拖拽来源。</param>
    /// <returns>配置好样式和拖拽行为的 Border 元素。</returns>
    Border HomeCardDragHandle(string id)
    {
        var handle = new Border
        {
            Width = 32,
            Height = 32,
            MinWidth = 32,
            VerticalAlignment = VerticalAlignment.Bottom,
            Background = ComboSurfaceBrush,
            BorderBrush = ComboBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Tag = "home-drag:" + id,
            Child = new FontIcon
            {
                Glyph = "\uE700", // Segoe Fluent Icons 中的拖拽图标
                FontSize = 14,
                Foreground = ComboTextBrush,
            },
        };
        // 设置工具提示和自动化名称，提升可访问性
        ToolTipService.SetToolTip(handle, Ui("Drag to move"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(handle, Ui("Drag to move"));
        // 为该手柄启用原生拖拽行为
        EnableHomeCardDrag(handle, id);
        return handle;
    }

    /// <summary>
    /// 为指定元素启用首页卡片的原生拖拽（Native Drag & Drop）行为。
    /// 通过指针事件检测拖拽意图（按下后移动超过阈值），
    /// 然后调用 <see cref="FrameworkElement.StartDragAsync"/> 启动系统级拖拽。
    /// 同时处理拖拽开始、完成、取消等生命周期事件。
    /// </summary>
    /// <param name="element">要启用拖拽的 UI 元素（通常是拖拽手柄或卡片容器）。</param>
    /// <param name="id">卡片 ID。</param>
    void EnableHomeCardDrag(FrameworkElement element, string id)
    {
        element.CanDrag = true;
        // 记录指针按下时的起始位置，用于判断是否达到拖拽阈值
        Windows.Foundation.Point? origin = null;

        // 指针按下：记录起始位置并捕获指针，以便跟踪后续移动
        element.PointerPressed += (_, args) =>
        {
            var point = args.GetCurrentPoint(element);
            // 仅在首页自定义模式下、无任务运行时、且为左键按下时才响应
            if (
                !homeCustomizeMode
                || page != "home"
                || task != null
                || !point.Properties.IsLeftButtonPressed
            )
                return;
            origin = point.Position;
            element.CapturePointer(args.Pointer);
            args.Handled = true;
        };

        // 指针移动：检测是否超过拖拽阈值（6 像素），超过则启动原生拖拽
        element.PointerMoved += async (_, args) =>
        {
            if (origin is not { } start || homeNativeDragRunning)
                return;
            var point = args.GetCurrentPoint(element);
            // 验证指针状态：左键按下，或触摸接触且非右键/中键
            if (
                !(
                    point.Properties.IsLeftButtonPressed
                    || point.IsInContact
                        && !point.Properties.IsRightButtonPressed
                        && !point.Properties.IsMiddleButtonPressed
                )
            )
            {
                origin = null;
                return;
            }
            // 移动距离未达到 6 像素阈值，不触发拖拽（避免误触）
            if (
                Math.Abs(point.Position.X - start.X) < 6
                && Math.Abs(point.Position.Y - start.Y) < 6
            )
                return;

            // 达到阈值，启动原生拖拽
            origin = null;
            homeNativeDragRunning = true;
            args.Handled = true;
            element.ReleasePointerCapture(args.Pointer);
            try
            {
                await element.StartDragAsync(point);
            }
            catch (Exception ex)
            {
                RuntimeLog.Write("HOME DRAG", ex.ToString());
                await Error(ex);
            }
            finally
            {
                // 无论拖拽成功与否，都重置拖拽状态
                homeNativeDragRunning = false;
                homeDraggedCardId = null;
                homeDropHandled = false;
            }
        };

        // 指针释放：清除起始位置并释放指针捕获
        element.PointerReleased += (_, args) =>
        {
            origin = null;
            element.ReleasePointerCapture(args.Pointer);
        };
        // 指针操作取消或捕获丢失：清除起始位置
        element.PointerCanceled += (_, _) => origin = null;
        element.PointerCaptureLost += (_, _) => origin = null;

        // 拖拽即将开始：验证条件并准备拖拽数据
        element.DragStarting += (_, args) =>
        {
            if (!homeCustomizeMode || page != "home" || task != null)
            {
                args.Cancel = true;
                homeNativeDragRunning = false;
                return;
            }
            homeNativeDragRunning = true;
            PrepareHomeCardDrag(args.Data, id);
            // 拖拽开始时关闭可能打开的抽屉，避免遮挡
            CloseCommunityFilterDrawer();
        };

        // 拖拽完成（无论成功放下还是取消）：重置所有拖拽状态
        element.DropCompleted += (_, _) =>
        {
            homeNativeDragRunning = false;
            homeDraggedCardId = null;
            homeDropHandled = false;
        };
    }

    /// <summary>
    /// 处理首页卡片拖拽经过（DragOver）事件。
    /// 当拖拽的卡片经过某个目标卡片上方时触发，
    /// 用于设置拖拽操作的接受类型和显示拖拽提示文字。
    /// </summary>
    void HomeCard_DragOver(object sender, DragEventArgs args)
    {
        // 仅在首页自定义模式下、无任务运行时、且为首页卡片拖拽时才响应
        if (!homeCustomizeMode || page != "home" || task != null || !IsHomeCardDrag(args.DataView))
            return;
        // 从拖拽数据中获取被拖拽卡片的 ID
        var id = args.DataView.Properties.TryGetValue(HomeCardDragFormat, out var value)
            ? value as string
            : homeDraggedCardId;
        // 根据卡片是否已存在设置接受的操作类型（移动或复制）
        args.AcceptedOperation = store.Config.Settings.HomeCards.Any(c => c.Id == id)
            ? DataPackageOperation.Move
            : DataPackageOperation.Copy;
        // 显示拖拽提示文字
        args.DragUIOverride.Caption = Ui("Move card here");
        args.Handled = true;
    }

    /// <summary>
    /// 处理首页卡片放置（Drop）事件。
    /// 将拖拽的卡片移动到目标位置，支持在目标卡片的前半部分或后半部分插入。
    /// 操作失败时自动回滚到拖拽前的布局。
    /// </summary>
    /// <param name="args">拖拽事件参数，包含拖拽数据。</param>
    /// <param name="target">放置目标元素，用于计算插入位置。</param>
    /// <param name="targetId">目标卡片 ID（若放置到空白区域则为 null）。</param>
    async Task DropHomeCard(DragEventArgs args, FrameworkElement target, string? targetId)
    {
        // 防止重复处理，且仅在有效条件下响应
        if (
            homeDropHandled
            || !homeCustomizeMode
            || page != "home"
            || task != null
            || !IsHomeCardDrag(args.DataView)
        )
            return;
        args.Handled = true;
        homeDropHandled = true;
        // 获取异步延迟令牌，确保异步操作完成前拖拽系统不会提前结束
        var deferral = args.GetDeferral();
        var cards = store.Config.Settings.HomeCards;
        // 保存拖拽前的卡片布局快照，用于失败时回滚
        var before = cards.ToArray();
        bool changed = false;
        Exception? failure = null;
        try
        {
            // 从拖拽数据中读取被拖拽卡片的 ID
            var data = args.DataView.Properties.TryGetValue(HomeCardDragFormat, out var metadata)
                ? metadata
                : await args.DataView.GetDataAsync(HomeCardDragFormat);
            if (data is not string id)
                return;
            // 根据放置位置相对于目标元素中心的位置，决定插入到目标之前还是之后
            var position = args.GetPosition(target);
            var after =
                targetId != null && Grid.GetColumnSpan(target) == 1
                    ? position.X > target.ActualWidth / 2   // 单列卡片：以水平中点为界
                    : position.Y > target.ActualHeight / 2; // 跨列卡片：以垂直中点为界
            // 执行卡片移动/插入操作
            changed = HomeCardLayout.Move(cards, id, targetId, after);
            if (changed)
                await store.Save();
        }
        catch (Exception ex)
        {
            // 操作失败：回滚到拖拽前的布局
            cards.Clear();
            cards.AddRange(before);
            failure = ex;
        }
        finally
        {
            deferral.Complete();
        }
        // 在原生拖拽完全结束后再执行后续操作（显示错误或重新渲染），
        // 避免在拖拽源仍活跃时修改其内容或弹出对话框导致冲突。
        if (failure != null)
            DispatcherQueue.TryEnqueue(async () => await Error(failure));
        else if (changed && page == "home")
            DispatcherQueue.TryEnqueue(Render);
    }

    /// <summary>
    /// 打开"添加卡片"抽屉面板。
    /// 列出所有尚未添加到首页的可用卡片，
    /// 用户可通过点击按钮直接添加，或拖拽卡片到首页指定位置。
    /// </summary>
    /// <param name="opener">触发打开抽屉的按钮元素。</param>
    void OpenHomeCardDrawer(Button opener)
    {
        var content = new StackPanel { Spacing = 12 };

        // 遍历所有可添加的卡片类型
        foreach (
            var (id, label) in new[]
            {
                ("game", "Launch game"),
                ("performance", "性能监视器"),
                ("note", "笔记"),
                ("news", "Minecraft 新闻"),
            }
        )
        {
            // 跳过已添加到首页的卡片
            if (store.Config.Settings.HomeCards.Any(c => c.Id == id))
                continue;

            // 创建"添加"按钮，点击后将卡片追加到首页末尾
            var add = Action(
                Ui("Add") + " " + Ui(label),
                async (_, _) =>
                {
                    if (!HomeCardLayout.Move(store.Config.Settings.HomeCards, id))
                        return;
                    await SaveHomeLayout();
                    Render();
                }
            );
            add.Tag = "home-add:" + id;
            add.HorizontalAlignment = HorizontalAlignment.Stretch;

            // 构建行布局：左侧为拖拽手柄，右侧为添加按钮
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }
            );
            row.Children.Add(HomeCardDragHandle(id));
            Grid.SetColumn(add, 1);
            row.Children.Add(add);

            // 用卡片容器包裹整行，并启用拖拽（支持拖到首页指定位置）
            var available = Card(row);
            EnableHomeCardDrag(available, id);
            content.Children.Add(available);
        }

        // 若所有卡片均已添加，显示提示文字
        if (content.Children.Count == 0)
            content.Children.Add(Text("All available cards have been added."));

        // 复用社区筛选抽屉的 UI 框架来展示添加卡片面板
        OpenCommunityFilterDrawer(content, opener, () => Task.CompletedTask, () => { });
        CommunityFilterDrawerTitle.Text = Ui("Add cards");
        CommunityFilterDrawerHint.Text = Ui("Click to add, or drag a card onto the home page.");
        // 隐藏抽屉底部操作栏（添加卡片无需确认/取消按钮）
        CommunityFilterDrawerFooter.Visibility = Visibility.Collapsed;
        // 设置关闭按钮的提示和自动化名称
        ToolTipService.SetToolTip(CommunityFilterCloseButton, Ui("Close"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
            CommunityFilterCloseButton,
            Ui("Close")
        );
    }
}