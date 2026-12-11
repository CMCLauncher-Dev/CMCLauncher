// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 关于页致谢信息：提供"关于"页面展示的致谢与许可条目。
//
// About  page  acknowledgements:  provides  the  acknowledgement  and  license 
// entries  shown  on  the  "About"  page.
// ============================================================================

// ============================================================================
// 致谢数据：贡献者与所依赖的开源项目列表。
//
// Acknowledgement data: lists of contributors and the open-source projects
// this launcher depends on.
// ============================================================================

namespace CMCLauncher;

// 致谢条目：名称、链接、图标文件名。
// Acknowledgement entry: display name, URL, and icon file name.
public sealed record Acknowledgement(string Name, string Url, string Image);

// “关于”页面的致谢数据：贡献者与所依赖的开源项目。
// Acknowledgement data for the "About" page: contributors and the
// open-source projects this launcher depends on.
public static class AboutAcknowledgements
{
    // 项目贡献者列表。
    // List of project contributors.
    public static IReadOnlyList<Acknowledgement> Contributors { get; } =
    [
        new("Ctoy", "https://github.com/com-in", "ctoy.png"),
        new("Fuzhu", "https://github.com/fuzhulike", "fuzhu.png"),
        new("qin111018", "https://github.com/qin111018", "qin111018.png"),
        new("XiaoUGame", "https://github.com/XiaoUGame", "xiaougame.png"),
    ];

    // 依赖的开源项目列表。
    // List of open-source projects this launcher depends on.
    public static IReadOnlyList<Acknowledgement> Projects { get; } =
    [
        new(".NET", "https://github.com/dotnet/runtime", "dotnet.png"),
        new("WinUI 3", "https://github.com/microsoft/microsoft-ui-xaml", "winui.png"),
        new("Avalonia", "https://github.com/AvaloniaUI/Avalonia", "avalonia.png"),
        new("FluentAvalonia", "https://github.com/amwx/FluentAvalonia", "avalonia.png"),
        new("AngleSharp", "https://github.com/AngleSharp/AngleSharp", "anglesharp.png"),
        new("Markdig", "https://github.com/xoofx/markdig", "frp.png"),
        new("frp", "https://github.com/fatedier/frp", "frp.png"),
        new("Terracotta · © burningtnt", TerracottaManager.SourceUrl, "terracotta.png"),
        new("BMCLAPI · bangbang93", "https://bmclapidoc.bangbang93.com/", "bmclapi.png"),
    ];
}
