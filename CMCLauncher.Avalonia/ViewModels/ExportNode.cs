// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 导出树节点：表示导出对话框中文件/目录树的一个条目，支持层级结构与
// 选中状态向下级联（"全选/全不选"交互），并继承 ObservableState 以支持
// UI 数据绑定。
//
// Export tree node: represents an entry in the file/directory tree of the
// export dialog, supporting a hierarchical structure and downward cascading
// of the selected state ("select all / deselect all" interaction), and
// inheriting from ObservableState for UI data binding.
// ============================================================================

namespace CMCLauncher.Avalonia.ViewModels;

/// <summary>
/// 导出树节点：表示导出对话框中文件/目录树的一个条目。
/// Export tree node: represents an entry in the file/directory tree of the export dialog.
/// 支持层级结构（目录包含子节点），选中状态会向下级联到所有子节点，
/// 用于"全选/全不选"的交互行为。
/// Supports a hierarchical structure (directories contain child nodes); the selected state
/// cascades down to all child nodes, used for the "select all / deselect all" interaction.
/// 继承 <see cref="ObservableState"/> 以支持 UI 数据绑定（选中状态变化时通知视图刷新）。
/// Inherits from <see cref="ObservableState"/> to support UI data binding (notifies the view
/// to refresh when the selected state changes).
/// </summary>
/// <param name="path">该节点对应的文件/目录完整路径。The full path of the file/directory this node represents.</param>
/// <param name="label">显示在树节点上的名称（通常为文件名或目录名）。The name displayed on the tree node (usually the file or directory name).</param>
/// <param name="selected">初始选中状态。The initial selected state.</param>
public sealed class ExportNode(string path, string label, bool selected) : ObservableState
{
    /// <summary>选中状态的内部存储字段（通过 <see cref="Set"/> 触发变更通知）。Internal backing field for the selected state (change notifications are raised via <see cref="Set"/>).</summary>
    bool isSelected = selected;

    /// <summary>该节点对应的文件/目录完整路径。The full path of the file/directory this node represents.</summary>
    public string Path { get; } = path;

    /// <summary>显示在树节点上的名称（通常为文件名或目录名）。The name displayed on the tree node (usually the file or directory name).</summary>
    public string Label { get; } = label;

    /// <summary>子节点列表（目录节点包含其下的文件和子目录，文件节点为空）。The list of child nodes (directory nodes contain their files and subdirectories; file nodes are empty).</summary>
    public List<ExportNode> Children { get; } = [];

    /// <summary>是否为文件节点（true=文件，false=目录）。Whether this is a file node (true = file, false = directory).</summary>
    public bool IsFile { get; set; }

    /// <summary>
    /// 选中状态。
    /// The selected state.
    /// 设置时会向下级联到所有子节点（实现"全选/全不选"行为），
    /// 但子节点的变化不会向上传播到父节点。
    /// When set, it cascades down to all child nodes (implementing the "select all / deselect all" behavior),
    /// but changes to child nodes do not propagate up to the parent.
    /// </summary>
    public bool Selected
    {
        get => isSelected;
        set
        {
            // Set 触发 ObservableState 的变更通知（UI 刷新）
            // Set raises the ObservableState change notification (UI refresh).
            // 仅当值实际变化时才级联，避免不必要的递归
            // Only cascade when the value actually changes, to avoid unnecessary recursion.
            if (Set(ref isSelected, value))
                foreach (var child in Children)
                    child.Selected = value;
        }
    }

    /// <summary>
    /// 递归收集该节点下所有被选中的文件路径。
    /// Recursively collects all selected file paths under this node.
    /// 文件节点：选中时返回自身路径，未选中时返回空。
    /// File node: returns its own path when selected, empty when not.
    /// 目录节点：递归收集所有子节点中被选中的文件路径。
    /// Directory node: recursively collects the selected file paths from all child nodes.
    /// </summary>
    /// <returns>所有被选中的文件路径集合。The collection of all selected file paths.</returns>
    public IEnumerable<string> Files() =>
        IsFile
            ? Selected
                ? [Path]
                : []
            : Children.SelectMany(c => c.Files());
}
