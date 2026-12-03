// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口扩展（partial）：提供资源详情页加载行为的自动化验证方法。本文件验证资源详情页在异步请求、超时、分页、取消、导航切换等各种场景下的正确行为，
// 确保
// UI  响应性与数据一致性。
//
// Main  window  (partial):  provides  automated  verification  methods  for 
// resource  detail  page  loading  behavior.  Verifies  correct  behavior 
// under  async  requests,  timeouts,  pagination,  cancellation,  and 
// navigation  switching,  ensuring  UI  responsiveness  and  data 
// consistency.
// ============================================================================

using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;

namespace CMCLauncher.WinUI;

/// <summary>
/// 主窗口扩展（partial）：提供资源详情页加载行为的自动化验证方法。
/// 本文件验证资源详情页在异步请求、超时、分页、取消、导航切换等
/// 各种场景下的正确行为，确保 UI 响应性与数据一致性。
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>
    /// 验证资源详情页的加载行为，覆盖以下场景：
    /// - 传输准备阶段在 UI 线程之外执行
    /// - 取消操作能终止等待（即使传输层忽略取消）
    /// - 版本请求挂起时项目元数据仍可见
    /// - 不合作的版本请求超时后不删除项目元数据
    /// - 大列表分组渲染（初始展开组仅渲染 30 行）
    /// - "加载更多"追加下一批版本
    /// - 折叠的分组在展开时填充内容
    /// - 万级版本列表仅加载第一页
    /// - 版本页加载失败时保留详情并提供重试
    /// - 重试保持偏移量并去重重复文件 ID
    /// - 导航离开后迟到的版本页无法替换当前页面
    /// </summary>
    /// <param name="check">断言回调，接收验证结果（是否通过）和描述信息。</param>
    async Task VerifyResourceDetailLoading(Action<bool, string> check)
    {
        // 保存所有将被修改的字段原始值，以便在 finally 中恢复
        var savedProject = fetchProject;
        var savedVersions = fetchProjectVersions;
        var savedVersionPage = fetchProjectVersionPage;
        fetchProjectVersionPage = null;
        var savedTimeout = resourceDetailTimeout;
        var savedSelection = selected;
        var savedCategory = communityGameCategory;
        var savedPage = page;
        var savedSelectedProject = selectedProject;
        // 创建一个永不完成的任务，用于模拟挂起的版本请求
        var never = new TaskCompletionSource<List<CommunityVersion>>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        try
        {
            // ===== 场景 1：传输准备阶段在 UI 线程之外执行 =====
            // 模拟进入异步请求之前就阻塞的传输准备阶段
            using var release = new ManualResetEventSlim();
            var entered = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
            using var cancellation = new CancellationTokenSource();
            var uiThread = Environment.CurrentManagedThreadId;
            var fetchThread = uiThread;
            // 调用 LoadResourceDetail，其 fetch 委托会记录执行线程并阻塞等待释放
            var pending = LoadResourceDetail<int>(
                (_, _) =>
                {
                    fetchThread = Environment.CurrentManagedThreadId;
                    entered.SetResult();
                    // 阻塞最多 5 秒，直到 finally 中 release.Set() 释放
                    release.Wait(TimeSpan.FromSeconds(5));
                    return Task.FromResult(1);
                },
                "fixture",
                cancellation.Token
            );
            try
            {
                // 等待 fetch 委托实际执行（最多 2 秒）
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
                // 验证 fetch 委托不在 UI 线程上执行
                check(
                    fetchThread != uiThread,
                    "detail transport preparation runs outside the UI thread"
                );
                // 触发取消，验证即使传输层忽略取消，等待也能结束
                cancellation.Cancel();
                var cancelled = false;
                try
                {
                    await pending.WaitAsync(TimeSpan.FromSeconds(2));
                }
                catch (OperationCanceledException)
                {
                    cancelled = true;
                }
                check(cancelled, "detail wait ends even when the transport ignores cancellation");
            }
            finally
            {
                // 释放阻塞，确保 fetch 委托能继续执行完毕
                release.Set();
            }

            // ===== 场景 2：版本请求挂起时项目元数据仍可见 =====
            // 设置 fetchProject 立即返回项目元数据，fetchProjectVersions 永不完成
            fetchProject = (_, _) =>
                Task.FromResult(
                    new CommunityProject("responsive-detail", "summary", "", "", 0, 0, [])
                );
            fetchProjectVersions = (_, _) => never.Task;
            // 设置选中的项目为 CurseForge 来源的 fixture
            selectedProject = new SearchResult(
                "curseforge:1",
                "fixture",
                "",
                "mod",
                "",
                0,
                "curseforge"
            );
            page = "resource-detail";
            resourceDetailTimeout = TimeSpan.FromSeconds(2);
            // 启动渲染，但不立即等待完成
            var render = RenderAsync();
            // 轮询等待项目元数据文本出现在页面上（最多 100 次 × 10ms = 1 秒）
            for (var attempt = 0; attempt < 100; attempt++)
            {
                if (
                    Descendants(PageBody)
                        .OfType<TextBlock>()
                        .Any(t => t.Text == "responsive-detail")
                )
                    break;
                await Task.Delay(10);
            }
            // 验证渲染仍在进行中（版本请求未完成），但项目元数据已可见
            check(
                !render.IsCompleted
                    && Descendants(PageBody)
                        .OfType<TextBlock>()
                        .Any(t => t.Text == "responsive-detail"),
                "project metadata is visible while version requests are pending"
            );
            // 等待渲染完成（版本请求应超时）
            await render.WaitAsync(TimeSpan.FromSeconds(5));
            // 验证超时后项目元数据仍在，且显示"加载超时"提示
            check(
                Descendants(PageBody).OfType<TextBlock>().Any(t => t.Text == "responsive-detail")
                    && Descendants(PageBody)
                        .OfType<TextBlock>()
                        .Any(t => t.Text.Contains("加载超时")),
                "uncooperative version requests time out without removing project metadata"
            );
            // 让永不完成的任务以异常结束，避免后续干扰
            never.SetException(new IOException("late fixture failure"));

            // ===== 场景 3：大列表分组渲染 =====
            // 重置状态，设置 fetchProjectVersions 返回 1000 个版本
            selected = null;
            communityGameCategory = "全部";
            resourceDetailTimeout = savedTimeout;
            fetchProjectVersions = (_, _) =>
                Task.FromResult(
                    Enumerable
                        .Range(0, 1000)
                        .Select(i => new CommunityVersion(
                            i.ToString(),
                            "file-" + i,
                            i.ToString(),
                            "release",
                            "2026-10-30",
                            ["1.21.1", "1.20.1"],
                            ["fabric"]
                        ))
                        .ToList()
                );
            await RenderAsync();
            // 获取页面上所有分组（Expander）
            var groups = Descendants(PageBody).OfType<Expander>().ToArray();
            var first = (StackPanel)groups[0].Content;
            var second = (StackPanel)groups[1].Content;
            // 验证初始展开的分组仅渲染 30 行（31 个子元素 = 30 行 + 1 个"加载更多"按钮），
            // 折叠的分组不渲染任何行
            check(
                first.Children.Count == 31 && second.Children.Count == 0,
                "large detail lists render only 30 rows in the initially expanded group"
            );
            // 点击"加载更多"按钮，验证追加下一批 30 个版本
            var more = first.Children.OfType<Button>().Single();
            (
                (IInvokeProvider)new ButtonAutomationPeer(more).GetPattern(PatternInterface.Invoke)
            ).Invoke();
            await Task.Delay(50);
            check(first.Children.Count == 61, "load more appends the next 30 versions");
            // 展开第二个分组，验证折叠的分组在展开时填充内容
            groups[1].IsExpanded = true;
            await Task.Delay(50);
            check(second.Children.Count == 31, "collapsed version groups populate on expansion");

            // ===== 场景 4：万级版本列表仅加载第一页 =====
            // 设置分页委托，记录每次请求的偏移量
            var offsets = new List<int>();
            var failPage = false;
            fetchProjectVersionPage = async (_, offset, limit, ct) =>
            {
                offsets.Add(offset);
                await Task.Delay(10, ct);
                // 模拟第一次分页请求失败
                if (failPage)
                {
                    failPage = false;
                    throw new IOException("version page fixture failure");
                }
                return new(
                    Enumerable
                        .Range(offset == 0 ? 0 : offset - 1, limit)
                        .Select(i => new CommunityVersion(
                            i.ToString(),
                            "paged-file-" + i,
                            "",
                            "release",
                            "2026-10-30",
                            ["1.21.1"],
                            ["neoforge"]
                        ))
                        .ToArray(),
                    offset,
                    offset + limit,
                    10000
                );
            };
            await RenderAsync();
            // 辅助函数：查找"加载更多"分页按钮
            Button MorePage() =>
                Descendants(PageBody)
                    .OfType<Button>()
                    .Single(b => b.Tag?.ToString() == "resource-version-page-more");
            // 辅助函数：点击分页按钮并等待其变为可用状态
            async Task ClickMorePage()
            {
                (
                    (IInvokeProvider)
                        new ButtonAutomationPeer(MorePage()).GetPattern(PatternInterface.Invoke)
                ).Invoke();
                for (var i = 0; i < 200 && !MorePage().IsEnabled; i++)
                    await Task.Delay(10);
            }
            // 验证初始仅加载第一页（偏移量 0），且"加载更多"按钮可用
            check(
                offsets.SequenceEqual([0]) && MorePage().IsEnabled,
                "a 10000-version CurseForge detail loads just its first page"
            );
            // ===== 场景 5：版本页加载失败时保留详情并提供重试 =====
            failPage = true;
            await ClickMorePage();
            // 验证失败后页面仍显示详情，且"加载更多"按钮可用（可重试）
            check(
                Descendants(PageBody)
                    .OfType<TextBlock>()
                    .Any(t => t.Text.Contains("version page fixture failure"))
                    && MorePage().IsEnabled,
                "failed version pages retain the detail and offer retry"
            );
            // ===== 场景 6：重试保持偏移量并去重 =====
            await ClickMorePage();
            // 验证偏移量序列为 [0, 50, 50]（首次 + 失败 + 重试），
            // 且状态文本显示去重后的版本数（99）
            check(
                offsets.SequenceEqual([0, 50, 50])
                    && Descendants(PageBody)
                        .OfType<TextBlock>()
                        .Any(t =>
                            t.Tag?.ToString() == "resource-version-page-status"
                            && t.Text.Contains("99")
                        ),
                "version page retry keeps its offset and deduplicates repeated file IDs"
            );
            // ===== 场景 7：导航离开后迟到的版本页无法替换当前页面 =====
            // 创建一个延迟完成的分页任务
            var latePage = new TaskCompletionSource<CommunityVersionPage>(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
            fetchProjectVersionPage = (_, _, _, _) => latePage.Task;
            // 重新进入详情页以捕获新的委托，然后在其初始页完成前离开
            var pendingRender = RenderAsync();
            await Task.Delay(30);
            page = "discover";
            await RenderAsync();
            // 此时才让迟到的分页任务完成，携带"STALE VERSION PAGE"标记
            latePage.SetResult(
                new([new("late", "STALE VERSION PAGE", "", "release", "", ["1.21.1"], [])], 0, 1, 1)
            );
            await pendingRender;
            // 验证迟到的版本页内容未出现在当前页面上
            check(
                !Descendants(PageBody).OfType<TextBlock>().Any(t => t.Text == "STALE VERSION PAGE"),
                "late CurseForge version pages cannot replace the page after navigation"
            );
        }
        finally
        {
            // 恢复所有原始状态
            fetchProject = savedProject;
            fetchProjectVersions = savedVersions;
            fetchProjectVersionPage = savedVersionPage;
            resourceDetailTimeout = savedTimeout;
            selected = savedSelection;
            communityGameCategory = savedCategory;
            selectedProject = savedSelectedProject;
            page = savedPage;
            // 让永不完成的任务正常结束，避免悬挂
            never.TrySetResult([]);
        }
    }
}