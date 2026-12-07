// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（partial）：内联确认部分，提供就地确认交互（替代模态对话框）。
//
// Main  window  (partial):  the  inline  confirmation,  providing  in-place 
// confirmation  interactions  (instead  of  modal  dialogs).
// ============================================================================

using Avalonia.Controls;

namespace CMCLauncher.Avalonia.Views;

public sealed partial class MainWindow
{
    // 创建一个带内联确认弹层的按钮：点击后弹出提示与"确认/取消"按钮，
    // 确认后执行 confirmed 回调（替代模态对话框）。
    // Creates a button with an inline confirmation flyout: clicking it shows a
    // prompt with confirm/cancel buttons, and executes the confirmed callback
    // on confirmation (replacing a modal dialog).
    Button ConfirmationButton(
        string label,
        string prompt,
        Func<Task> confirmed,
        string confirmLabel = "Delete"
    )
    {
        // 弹层内容：提示文本 + 确认/取消按钮行。
        // Flyout content: prompt text + a row of confirm/cancel buttons.
        var flyout = new Flyout();
        var button = Btn(label, () => Task.CompletedTask);
        flyout.Content = Stack(
            T(prompt),
            Row(
                DangerButton(
                    confirmLabel,
                    async () =>
                    {
                        flyout.Hide();
                        await confirmed();
                    }
                ),
                Btn(
                    "Cancel",
                    () =>
                    {
                        flyout.Hide();
                        return Task.CompletedTask;
                    }
                )
            )
        );
        button.Flyout = flyout;
        return button;
    }
}
