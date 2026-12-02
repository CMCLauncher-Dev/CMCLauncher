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
    Button ConfirmationButton(
        string label,
        string prompt,
        Func<Task> confirmed,
        string confirmLabel = "Delete"
    )
    {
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