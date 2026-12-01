namespace CMCLauncher.Avalonia.ViewModels;

/// <summary>
/// 导出树节点：表示导出对话框中文件/目录树的一个条目。
/// 支持层级结构（目录包含子节点），选中状态会向下级联到所有子节点，
/// 用于"全选/全不选"的交互行为。
/// 继承 <see cref="ObservableState"/> 以支持 UI 数据绑定（选中状态变化时通知视图刷新）。
/// </summary>
/// <param name="path">该节点对应的文件/目录完整路径。</param>
/// <param name="label">显示在树节点上的名称（通常为文件名或目录名）。</param>
/// <param name="selected">初始选中状态。</param>
public sealed class ExportNode(string path, string label, bool selected) : ObservableState
{
    /// <summary>选中状态的内部存储字段（通过 <see cref="Set"/> 触发变更通知）。</summary>
    bool isSelected = selected;

    /// <summary>该节点对应的文件/目录完整路径。</summary>
    public string Path { get; } = path;

    /// <summary>显示在树节点上的名称（通常为文件名或目录名）。</summary>
    public string Label { get; } = label;

    /// <summary>子节点列表（目录节点包含其下的文件和子目录，文件节点为空）。</summary>
    public List<ExportNode> Children { get; } = [];

    /// <summary>是否为文件节点（true=文件，false=目录）。</summary>
    public bool IsFile { get; set; }

    /// <summary>
    /// 选中状态。
    /// 设置时会向下级联到所有子节点（实现"全选/全不选"行为），
    /// 但子节点的变化不会向上传播到父节点。
    /// </summary>
    public bool Selected
    {
        get => isSelected;
        set
        {
            // Set 触发 ObservableState 的变更通知（UI 刷新）
            // 仅当值实际变化时才级联，避免不必要的递归
            if (Set(ref isSelected, value))
                foreach (var child in Children)
                    child.Selected = value;
        }
    }

    /// <summary>
    /// 递归收集该节点下所有被选中的文件路径。
    /// 文件节点：选中时返回自身路径，未选中时返回空。
    /// 目录节点：递归收集所有子节点中被选中的文件路径。
    /// </summary>
    /// <returns>所有被选中的文件路径集合。</returns>
    public IEnumerable<string> Files() =>
        IsFile
            ? Selected
                ? [Path]
                : []
            : Children.SelectMany(c => c.Files());
}
