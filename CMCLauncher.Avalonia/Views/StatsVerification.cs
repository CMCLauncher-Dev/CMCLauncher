// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（partial）：系统状态面板的  UI  验证部分。
//
// Main  window  (partial):  UI  verification  for  the  system  status  panel.
// ============================================================================

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace CMCLauncher.Avalonia.Views;

public sealed partial class MainWindow
{
    // 验证系统状态面板与 WinUI 的 UI 一致性：
    // 1) 仪表盘包含 8 个区块（CPU/内存趋势等）；
    // 2) 窄窗口（<700px）时 8 行单列、宽窗口时 4 行双列，与 WinUI 自适应一致；
    // 3) 渲染截图存档用于视觉比对。
    // 验证期间临时切换为英文界面以保证断言稳定，结束后恢复。
    // Verifies the system status panel UI parity with WinUI:
    // 1) the dashboard has 8 sections (CPU/memory trends, etc.);
    // 2) narrow windows (<700px) use 8 single-column rows, wide windows use
    //    4 two-column rows, matching WinUI responsiveness;
    // 3) a screenshot is rendered for visual comparison.
    // The UI language is temporarily switched to English for stable assertions.
    async Task VerifyStatsParity(List<string> checks)
    {
        var saved = Width;
        var language = session.Store.Config.Settings.LauncherLanguage;
        try
        {
            session.Store.Config.Settings.LauncherLanguage = "en_us";
            BuildNavigation();
            await Navigate("stats");
            var dashboard = pageContent
                .GetVisualDescendants()
                .OfType<Grid>()
                .Single(c => Equals(c.Tag, "stats-dashboard"));
            // 断言：8 个仪表盘区块齐全。
            // Assert: all 8 dashboard sections are present.
            if (dashboard.Children.OfType<Border>().Count() != 8)
                throw new IOException("System status is missing WinUI dashboard sections.");
            // 在两种宽度下验证列数自适应（窄 8 行/宽 4 行）。
            // Verify column adaptation at two widths (narrow 8 rows / wide 4 rows).
            foreach (var width in new[] { 850d, 1280d })
            {
                Width = width;
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                dashboard.UpdateLayout();
                var narrow = dashboard.Bounds.Width < 700;
                if (
                    dashboard.RowDefinitions.Count != (narrow ? 8 : 4)
                    || dashboard.Children.Any(c => Grid.GetColumnSpan(c) != (narrow ? 2 : 1))
                )
                    throw new IOException("System status columns do not adapt like WinUI.");
            }
            // 渲染整窗截图并保存到验证目录。
            // Render a full-window screenshot and save it to the verification directory.
            using var bitmap = new RenderTargetBitmap(new PixelSize((int)Width, (int)Height));
            bitmap.Render(this);
            bitmap.Save(Path.Combine(VerificationDirectory!, "system-status.png"));
            checks.Add(
                "PASS system status CPU/memory trends, eight dashboard sections and responsive columns"
            );
        }
        finally
        {
            Width = saved;
            session.Store.Config.Settings.LauncherLanguage = language;
            BuildNavigation();
        }
    }
}
