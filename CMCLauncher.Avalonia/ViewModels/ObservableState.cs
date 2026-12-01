using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace CMCLauncher.Avalonia.ViewModels;

/// <summary>
/// 可观察状态基类：实现 <see cref="INotifyPropertyChanged"/> 接口，
/// 为 Avalonia UI 数据绑定提供属性变更通知能力。
/// 所有需要驱动 UI 刷新的 ViewModel 类都应继承此类。
/// </summary>
/// <remarks>
/// 提供两个核心辅助方法：
/// <list type="bullet">
/// <item><see cref="Changed"/>：手动触发指定属性的变更通知。</item>
/// <item><see cref="Set{T}"/>：设置字段值并在值实际变化时触发变更通知（避免无效刷新）。</item>
/// </list>
/// 两个方法均使用 <see cref="CallerMemberNameAttribute"/> 自动推断属性名，
/// 调用方无需手动传入属性名字符串。
/// </remarks>
public abstract class ObservableState : INotifyPropertyChanged
{
    /// <summary>属性变更事件（UI 数据绑定订阅此事件以刷新界面）。</summary>
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// 触发指定属性的变更通知。
    /// 用于计算属性或需要手动通知的场景（如 <see cref="OperationState.Elapsed"/>）。
    /// </summary>
    /// <param name="name">变更的属性名（默认通过 CallerMemberName 自动推断）。</param>
    protected void Changed([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new(name));

    /// <summary>
    /// 设置字段值并在值实际变化时触发变更通知。
    /// 值未变化时不触发通知（避免不必要的 UI 刷新）。
    /// </summary>
    /// <typeparam name="T">字段类型。</typeparam>
    /// <param name="field">要设置的字段（引用传递）。</param>
    /// <param name="value">新值。</param>
    /// <param name="name">属性名（默认通过 CallerMemberName 自动推断）。</param>
    /// <returns>true 表示值已变化并触发了通知，false 表示值未变化。</returns>
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        // 值未变化时直接返回，避免无效通知
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;
        field = value;
        Changed(name);
        return true;
    }
}

/// <summary>
/// 操作状态：表示一个后台/前台任务的执行状态，用于 UI 操作历史列表的绑定。
/// 跟踪任务的标题、阶段描述、执行状态、进度百分比、已接收数据量和耗时。
/// 继承 <see cref="ObservableState"/> 以支持 UI 数据绑定。
/// </summary>
/// <param name="title">操作标题（如"下载模组包"、"启动游戏"）。</param>
public sealed class OperationState(string title) : ObservableState
{
    /// <summary>操作标题（显示在操作历史列表中）。</summary>
    public string Title { get; } = title;

    /// <summary>当前阶段描述（如"正在下载…"、"正在验证…"）。</summary>
    string stage = "Processing…",
        /// <summary>执行状态（如"运行中"、"成功"、"失败"、"已取消"）。</summary>
        state = "Running";

    /// <summary>进度百分比 0~100（null 表示不确定进度，UI 显示为不定进度条）。</summary>
    double? progress;

    /// <summary>当前阶段描述（UI 绑定）。</summary>
    public string Stage
    {
        get => stage;
        set => Set(ref stage, value);
    }

    /// <summary>执行状态（UI 绑定）。</summary>
    public string State
    {
        get => state;
        set => Set(ref state, value);
    }

    /// <summary>
    /// 进度百分比 0~100（UI 绑定）。
    /// 设置时同时通知 <see cref="IsIndeterminate"/> 和 <see cref="Percent"/> 变更
    /// （因为这两个计算属性依赖 Progress 的值）。
    /// </summary>
    public double? Progress
    {
        get => progress;
        set
        {
            Set(ref progress, value);
            // 计算属性需要手动通知（CallerMemberName 无法自动推断）
            Changed(nameof(IsIndeterminate));
            Changed(nameof(Percent));
        }
    }

    /// <summary>是否正在运行（完成后设为 false）。</summary>
    public bool IsRunning { get; private set; } = true;

    /// <summary>完成时间（null 表示尚未完成）。</summary>
    DateTimeOffset? finished;

    /// <summary>
    /// 已耗时（格式化为 hh:mm:ss）。
    /// 运行中时实时计算（当前时间 - 开始时间），完成后固定为最终耗时。
    /// </summary>
    public string Elapsed => ((finished ?? DateTimeOffset.Now) - Started).ToString(@"hh\:mm\:ss");

    /// <summary>
    /// 触发耗时显示刷新（UI 定时器周期性调用，用于运行中实时更新耗时显示）。
    /// </summary>
    public void Tick() => Changed(nameof(Elapsed));

    /// <summary>
    /// 标记操作完成：记录完成时间，停止运行状态，通知 UI 刷新。
    /// 在任务成功/失败/取消后调用。
    /// </summary>
    public void Finish()
    {
        finished = DateTimeOffset.Now;
        IsRunning = false;
        Changed(nameof(IsRunning));
        Changed(nameof(IsIndeterminate));
        Tick();
    }

    /// <summary>是否为不确定进度（无进度值且正在运行 → UI 显示为旋转/闪烁的不定进度条）。</summary>
    public bool IsIndeterminate => !Progress.HasValue && IsRunning;

    /// <summary>进度百分比（无进度值时返回 0）。</summary>
    public double Percent => Progress ?? 0;

    /// <summary>操作开始时间（创建时自动记录）。</summary>
    public DateTimeOffset Started { get; } = DateTimeOffset.Now;

    /// <summary>已接收的总字节数（下载类操作使用）。</summary>
    public long Received { get; private set; }

    /// <summary>是否已接收数据（用于 UI 决定是否显示已下载量）。</summary>
    public bool HasReceived => Received > 0;

    /// <summary>已接收数据量的格式化文本（如"12.3 MiB"）。</summary>
    public string ReceivedText => $"{Received / 1048576.0:N1} MiB";

    /// <summary>
    /// 累加已接收的字节数（下载进度回调中调用）。
    /// 通知 UI 刷新已下载量显示。
    /// </summary>
    /// <param name="bytes">本次接收的字节数。</param>
    public void AddReceived(long bytes)
    {
        Received += bytes;
        Changed(nameof(HasReceived));
        Changed(nameof(ReceivedText));
    }
}
