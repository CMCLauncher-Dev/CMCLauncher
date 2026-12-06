// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（partial）：frpc  内网穿透的  UI  验证部分。
//
// Main  window  (partial):  UI  verification  for  frpc  tunneling.
// ============================================================================

using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace CMCLauncher.Avalonia.Views;

public sealed partial class MainWindow
{
    // 验证 frpc 内网穿透页面的 UI 行为：
    // 1) 创建/导入面板初始为折叠状态；
    // 2) "Save as" 能将编辑器内容填充到创建面板；
    // 3) 输出框只读且仅显示 FRPC 进程日志（隔离其他日志）。
    // Verifies the frpc tunneling page UI behavior:
    // 1) create/import panels start collapsed;
    // 2) "Save as" populates the creation editor with the editor content;
    // 3) the output box is read-only and shows only FRPC process logs.
    async Task VerifyFrpcParity(List<string> checks)
    {
        await Navigate("frpc");
        var controls = pageContent.GetVisualDescendants().OfType<Control>().ToArray();
        var create = controls.OfType<Expander>().Single(c => Equals(c.Tag, "frpc-new-panel"));
        var import = controls.OfType<Expander>().Single(c => Equals(c.Tag, "frpc-import-panel"));
        if (create.IsExpanded || import.IsExpanded)
            throw new IOException("FRP creation and import must start collapsed.");
        var editor = controls.OfType<TextBox>().Single(c => Equals(c.Tag, "frpc-editor"));
        editor.Text = "serverAddr = \"localhost\"";
        controls
            .OfType<Button>()
            .Single(c => Equals(c.Content, Ui("Save as")))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        // 断言：Save as 后创建面板展开且编辑器内容已填充。
        // Assert: after Save as, the create panel is expanded and the editor is populated.
        if (
            !create.IsExpanded
            || !create.GetVisualDescendants().OfType<TextBox>().Any(c => c.Text == editor.Text)
        )
            throw new IOException("FRP Save as did not populate the creation editor.");
        var output = controls.OfType<TextBox>().Single(c => Equals(c.Tag, "frpc-output"));
        session.Log("GAME", "unrelated-frpc-test-line");
        session.Log("FRPC", "frpc-output-test-line");
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        // 断言：输出框只读、包含 FRPC 日志行、且不含无关日志行。
        // Assert: output is read-only, contains the FRPC log line, and excludes unrelated lines.
        if (
            !output.IsReadOnly
            || output.Text?.Contains("frpc-output-test-line") != true
            || output.Text.Contains("unrelated-frpc-test-line")
        )
            throw new IOException("FRP output does not isolate its live process logs.");
        checks.Add("PASS FRP collapsed forms, Save as draft and live process-only output");
    }
}
