// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（partial）：frpc  内网穿透页面部分，用于配置和管理  frpc  隧道。
//
// Main  window  (partial):  the  frpc  tunnel  page,  for  configuring  and 
// managing  frpc  tunnels.
// ============================================================================

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace CMCLauncher.WinUI;

public sealed partial class MainWindow
{
    FrpcManager frpc = null!;
    readonly Queue<string> frpcLines = new();
    TextBox? frpcLogView;
    TextBlock? frpcStatus;
    Button? frpcStartButton,
        frpcStopButton;
    Task frpcAction = Task.CompletedTask;

    void MorePage() => ToolboxPage();

    void InitializeFrpc(string? configurationRoot = null)
    {
        frpc = new FrpcManager(store, core);
        frpcConfigs = new FrpcConfigurations(
            configurationRoot
                ?? PortableDataDirectory.Resolve(
                    Path.Combine(Program.WritableDirectory, "frpc", "configs"),
                    Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "CMCLauncher",
                        "frpc",
                        "configs"
                    )
                )
        );
        fetchFrpcReleases = frpc.Releases;
        frpc.Output += RecordFrpcOutput;
        frpc.Changed += () => DispatcherQueue.TryEnqueue(UpdateFrpcStatus);
        Closed += (_, _) => frpc.Dispose();
    }

    void RecordFrpcOutput(string output)
    {
        var line = FrpcManager.CleanOutput(output);
        // 常规日志也记录 frpc 输出，不依赖 DEBUG 开关或当前页面。
        RuntimeLog.Write("FRPC", line);
        DispatcherQueue.TryEnqueue(() =>
        {
            frpcLines.Enqueue($"[{DateTime.Now:HH:mm:ss}] {line}");
            while (frpcLines.Count > 500)
                frpcLines.Dequeue();
            if (page is "frpc" or "more" && frpcLogView != null)
                frpcLogView.Text = string.Join(Environment.NewLine, frpcLines);
        });
    }

    void UpdateFrpcStatus()
    {
        if (page is not ("frpc" or "more"))
            return;
        if (frpcStatus != null)
            frpcStatus.Text =
                frpc.Running
                    ? Ui("Running (check logs for connection status)") + " · " + frpc.ActiveVersion
                : frpc.ExitCode is { } code ? Ui("Stopped, exit code: ") + code
                : Ui("Stopped");
        if (frpcStartButton != null)
            frpcStartButton.IsEnabled =
                !frpc.Running
                && !backgroundWork.ContainsKey("frpc-process")
                && frpc.Installed().Contains(store.Config.Settings.FrpcVersion)
                && File.Exists(store.Config.Settings.FrpcConfigPath);
        if (frpcStopButton != null)
            frpcStopButton.IsEnabled = frpc.Running;
    }

    // 共享画刷随预设更新；原生预设则交还系统控件资源。
    void RefreshFrpcPalette()
    {
        var native = store.Config.Settings.ColorPreset == "native";
        foreach (var control in AppearanceElements(PageBody).OfType<Control>())
        {
            if (
                control is not (TextBox or Expander or Button)
                || control is Button { BorderThickness: { Left: 0, Top: 0, Right: 0, Bottom: 0 } }
            )
                continue;
            var resources =
                control is Expander
                    ? new Dictionary<string, object>
                    {
                        ["ExpanderHeaderBackground"] = ComboSurfaceBrush,
                        ["ExpanderHeaderBackgroundPointerOver"] = ComboHoverBrush,
                        ["ExpanderHeaderBackgroundPressed"] = ComboPressedBrush,
                        ["ExpanderHeaderForeground"] = ComboTextBrush,
                        ["ExpanderHeaderForegroundPointerOver"] = ComboTextBrush,
                        ["ExpanderContentBackground"] = ComboSurfaceBrush,
                        ["ExpanderContentBorderBrush"] = ComboBorderBrush,
                        ["ExpanderHeaderBorderBrush"] = ComboBorderBrush,
                    }
                : control is Button
                    ? new Dictionary<string, object>
                    {
                        ["ButtonBackgroundPointerOver"] = ComboHoverBrush,
                        ["ButtonBackgroundPressed"] = ComboPressedBrush,
                        ["ButtonForegroundPointerOver"] = ComboTextBrush,
                        ["ButtonForegroundPressed"] = ComboTextBrush,
                        ["ButtonBorderBrushPointerOver"] = ComboAccentBrush,
                    }
                : new Dictionary<string, object>
                {
                    ["TextControlHeaderForeground"] = ComboTextBrush,
                    ["TextControlBackground"] = ComboSurfaceBrush,
                    ["TextControlBackgroundPointerOver"] = ComboHoverBrush,
                    ["TextControlBackgroundFocused"] = ComboSurfaceBrush,
                    ["TextControlForeground"] = ComboTextBrush,
                    ["TextControlForegroundFocused"] = ComboTextBrush,
                    ["TextControlPlaceholderForeground"] = ComboMutedBrush,
                    ["TextControlBorderBrush"] = ComboBorderBrush,
                    ["TextControlBorderBrushFocused"] = ComboAccentBrush,
                };
            foreach (var pair in resources)
                if (native)
                    control.Resources.Remove(pair.Key);
                else
                    control.Resources[pair.Key] = pair.Value;
            if (control is TextBox input)
            {
                if (native)
                    input.ClearValue(TextBox.SelectionHighlightColorProperty);
                else
                    input.SelectionHighlightColor = ComboAccentBrush;
            }
            if (native)
            {
                control.ClearValue(Control.BackgroundProperty);
                control.ClearValue(Control.ForegroundProperty);
                control.ClearValue(Control.BorderBrushProperty);
            }
            else
            {
                control.Background = ComboSurfaceBrush;
                control.Foreground = ComboTextBrush;
                control.BorderBrush = ComboBorderBrush;
            }
        }
    }

    void FrpcPage()
    {
        Header(Ui("frpc"), Ui("INI / TOML configuration"));
        var settings = store.Config.Settings;
        var versions = frpc.Installed();
        if (!versions.Contains(settings.FrpcVersion))
            settings.FrpcVersion = versions.FirstOrDefault() ?? "";
        PageBody.Children.Add(
            Action(
                "Manage downloaded clients",
                (_, _) =>
                {
                    page = "settings";
                    expandedNavigation = "settings";
                    Render();
                }
            )
        );
        BuildFrpcConfigurations();
        frpcStatus = Text("", 14, true);
        frpcStartButton = Action(
            Ui("Start frpc"),
            async (_, _) =>
            {
                await SaveFrpcEditor();
                frpcAction = Run(
                    ct => frpc.Start(settings.FrpcVersion, settings.FrpcConfigPath, ct),
                    Ui("Start frpc"),
                    backgroundKey: "frpc-process"
                );
                await frpcAction;
                UpdateFrpcStatus();
            },
            true,
            independent: true
        );
        // 停止按钮不受启动器下载任务的禁用列表影响。
        frpcStopButton = new Button
        {
            Content = Ui("Stop frpc"),
            Padding = new Thickness(12, 7, 12, 7),
        };
        frpcStopButton.Click += async (_, _) =>
        {
            frpcStopButton.IsEnabled = false;
            try
            {
                await frpc.Stop();
                ShowToast(Ui("Stop frpc succeeded"));
            }
            catch (Exception ex)
            {
                await Error(ex);
            }
            finally
            {
                UpdateFrpcStatus();
            }
        };
        var processActions = new FlowPanel();
        processActions.Children.Add(frpcStartButton);
        processActions.Children.Add(frpcStopButton);
        PageBody.Children.Add(processActions);
        PageBody.Children.Add(frpcStatus);
        PageBody.Children.Add(
            Text(
                Ui(
                    "The client keeps running when switching pages and stops when the launcher closes."
                ),
                12
            )
        );
        frpcLogView = new TextBox
        {
            Text = string.Join(Environment.NewLine, frpcLines),
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 180,
            MaxHeight = 360,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            Tag = "frpc-output",
        };
        PageBody.Children.Add(frpcLogView);
        RefreshFrpcPalette();
        UpdateFrpcStatus();
    }
}