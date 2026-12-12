// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（partial）：控件部分，提供主窗口使用的各类控件构建逻辑。
//
// Main  window  (partial):  the  controls  part,  providing  the  construction 
// logic  for  various  controls  used  by  the  main  window.
// ============================================================================

using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Pickers;
using Windows.UI.ViewManagement;
using WinRT.Interop;

namespace CMCLauncher.WinUI;

public sealed partial class MainWindow
{
    readonly LocalizationCatalog localization = new(
        Path.Combine(Program.UserDirectory, "locales"),
        message => RuntimeLog.Write("WARN", message)
    );
    internal IReadOnlyList<InterfaceLanguage> InterfaceLanguages => localization.Languages;

    internal string Ui(string key) =>
        localization.Translate(store.Config.Settings.LauncherLanguage, key);

    internal string UiFormat(string key, params object?[] values) =>
        localization.Format(store.Config.Settings.LauncherLanguage, key, values);

    // 创建统一主题的文本块。size 是基础字号，bold 使用半粗体，selectable 允许框选并通过 Ctrl+C 复制，不显示右键菜单。
    // Creates a themed text block. size is the base font size, bold uses semibold, and selectable enables Ctrl+C copying without a context menu.
    internal TextBlock Text(
        string text,
        double size = 14,
        bool bold = false,
        bool selectable = false
    )
    {
        var block = new TextBlock
        {
            Text = Ui(text),
            FontSize = size,
            IsTextSelectionEnabled = selectable,
            Foreground = Brush(lightTheme ? "#303145" : "#F0F0FA"),
            FontWeight = bold
                ? Microsoft.UI.Text.FontWeights.SemiBold
                : Microsoft.UI.Text.FontWeights.Normal,
            TextWrapping = TextWrapping.Wrap,
        };
        SetOriginalAppearance(block, new() { FontSize = size });
        block.FontSize =
            size
            * (
                double.IsFinite(store.Config.Settings.UiFontSize)
                    ? Math.Clamp(store.Config.Settings.UiFontSize, 12, 22)
                    : 14
            )
            / 14;
        block.FontFamily = new FontFamily(
            string.IsNullOrWhiteSpace(store.Config.Settings.UiFontFamily)
                ? "Segoe UI Variable Text"
                : store.Config.Settings.UiFontFamily
        );
        if (selectable)
        {
            // 只保留 Ctrl+C 复制，不弹出系统文本右键菜单。
            // Keep Ctrl+C copy only; suppress the native text context menu.
            block.ContextRequested += (_, e) => e.Handled = true;
        }
        return block;
    }

    internal Button Action(
        string label,
        System.Action<object, RoutedEventArgs> click,
        bool primary = false,
        bool independent = false
    ) =>
        Action(
            label,
            (sender, args) =>
            {
                click(sender, args);
                return Task.CompletedTask;
            },
            primary,
            independent
        );

    // 页面操作共用异常处理和防重复点击逻辑，创建时也登记到任务按钮列表。
    internal Button Action(
        string label,
        Func<object, RoutedEventArgs, Task> click,
        bool primary = false,
        bool independent = false,
        bool personalizeOnLoad = true
    )
    {
        var button = new Button
        {
            Content = Ui(label),
            Padding = new Thickness(12, 7, 12, 7),
            MinWidth = 84,
            MinHeight = 34,
            CornerRadius = new CornerRadius(5),
            IsEnabled = independent || task == null,
        };
        if (personalizeOnLoad)
            button.Loaded += (_, _) => ApplyPersonalization();
        if (primary)
        {
            button.Background = Brush(PrimaryColor);
            button.Foreground = new SolidColorBrush(Colors.White);
            button.BorderThickness = new Thickness(0);
            button.Resources["ButtonBackgroundPointerOver"] = Brush(
                lightTheme ? "#507F44" : "#637DCD"
            );
            button.Resources["ButtonBackgroundPressed"] = Brush(lightTheme ? "#355B2D" : "#465DA5");
            button.Resources["ButtonForegroundPointerOver"] = new SolidColorBrush(Colors.White);
            button.Resources["ButtonForegroundPressed"] = new SolidColorBrush(Colors.White);
        }
        button.Click += async (sender, args) =>
        {
            RuntimeLog.Write("ACTION", "点击按钮 · " + label);
            button.IsEnabled = false;
            try
            {
                await click(sender, args);
                RuntimeLog.Write("ACTION", "按钮完成 · " + label);
            }
            catch (OperationCanceledException)
            {
                if (!independent)
                    Report("操作已取消");
                RuntimeLog.Write("CANCEL", label);
            }
            catch (Exception ex)
            {
                RuntimeLog.Write("ERROR", label + " · " + ex);
                await Error(ex, reportStatus: !independent);
            }
            finally
            {
                button.IsEnabled = (independent || task == null) && HomeButtonAvailable(button);
            }
        };
        if (!independent)
            taskButtons.Add(button);
        return button;
    }

    // 同时发生的错误只开一个对话框，完整异常由日志保留。
    internal async Task Error(Exception ex, bool reportStatus = true)
    {
        var message = string.IsNullOrWhiteSpace(ex.Message)
            ? $"{Ui("Operation incomplete")} ({ex.GetType().Name}, 0x{ex.HResult:X8})"
            : ex.Message;
        if (reportStatus)
            Report(message);
        if (dialogOpen)
            return;
        dialogOpen = true;
        try
        {
            var detail = message.Replace("\r\n", "\n").Replace('\r', '\n');
            var firstLine = Ui(
                detail
                    .Split(
                        '\n',
                        StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
                    )
                    .FirstOrDefault()
                ?? "操作失败"
            );
            await new ContentDialog
            {
                XamlRoot = Content.XamlRoot,
                RequestedTheme = lightTheme ? ElementTheme.Light : ElementTheme.Dark,
                Title = Ui("Operation incomplete"),
                Content =
                    $"{firstLine}\n\n{Ui("Detailed error information was written to the log.")}",
                CloseButtonText = Ui("OK"),
            }.ShowAsync();
        }
        finally
        {
            dialogOpen = false;
        }
    }

    internal Border Card(UIElement content) => CreateCard(content, new Thickness(16), 6);

    internal Border CompactCard(UIElement content) =>
        CreateCard(content, new Thickness(11, 7, 11, 7), 5);

    internal Border CreateCard(UIElement content, Thickness padding, double cornerRadius)
    {
        var card = new Border
        {
            Child = content,
            Padding = padding,
            CornerRadius = new CornerRadius(cornerRadius),
            BorderThickness = new Thickness(1),
        };
        ApplyCardTheme(card);
        themeCards.Add(card);
        return card;
    }

    internal async Task SelectInstance(Instance instance)
    {
        if (AnyGameLaunching)
            return;
        SetSelectedInstance(instance);
        await store.Save();
    }

    void SetSelectedInstance(Instance instance)
    {
        if (AnyGameLaunching)
            return;
        selected = instance;
        store.Config.SelectedInstanceId = instance.Id;
        world = null;
    }

    internal ComboBox InstanceSelector()
    {
        var combo = new BelowComboBox
        {
            ItemsSource = store.Config.Instances,
            DisplayMemberPath = nameof(Instance.Name),
            SelectedItem = selected,
            IsEnabled = !AnyGameLaunching,
            PlaceholderText = Ui("Select an instance"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        combo.SelectionChanged += async (_, _) =>
        {
            if (combo.SelectedItem is Instance instance && instance != selected)
            {
                await SelectInstance(instance);
                Render();
            }
        };
        return combo;
    }

    internal StackPanel Buttons(params Button[] buttons)
    {
        var panel = new StackPanel
        {
            Spacing = 8,
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        foreach (var button in buttons)
            panel.Children.Add(button);
        return panel;
    }

    readonly System.Runtime.CompilerServices.ConditionalWeakTable<byte[], BitmapImage> decodedModIcons = new();

    // 先用包内图标，再查项目图标缓存；读取或解码失败就显示占位图标。
    async Task<UIElement> ContentIcon(
        string file,
        string? project = null,
        byte[]? knownIcon = null,
        bool inspected = false
    )
    {
        var bytes = knownIcon;
        if (bytes == null && (!inspected || !string.IsNullOrEmpty(project)))
            bytes = await Task.Run(() =>
        {
            var embedded = inspected ? null : ContentManager.Icon(file);
            if (embedded != null || string.IsNullOrEmpty(project))
                return embedded;
            var iconRoot = Path.Combine(store.Library, "mod-icons");
            if (
                !Directory.Exists(iconRoot)
                || !System.Text.RegularExpressions.Regex.IsMatch(project, "^[a-zA-Z0-9]+$")
            )
                return null;
            var cached = Directory
                .EnumerateFiles(iconRoot, project + ".*", SearchOption.TopDirectoryOnly)
                .FirstOrDefault();
            return cached == null || new FileInfo(cached).Length > 8 * 1024 * 1024
                ? null
                : File.ReadAllBytes(cached);
        });
        var fallback = new Border
        {
            Width = 44,
            Height = 44,
            CornerRadius = new CornerRadius(6),
            Background = Brush(lightTheme ? "#EEEAF7" : "#343044"),
            Child = new FontIcon { Glyph = "\uE7FC", FontSize = 20 },
        };
        if (bytes == null)
            return fallback;
        try
        {
            if (decodedModIcons.TryGetValue(bytes, out var cached))
                return ModIconImage(cached);
            using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            using (var writer = new Windows.Storage.Streams.DataWriter(stream))
            {
                writer.WriteBytes(bytes);
                await writer.StoreAsync();
                writer.DetachStream();
            }
            stream.Seek(0);
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(stream);
            return ModIconImage(decodedModIcons.GetValue(bytes, _ => bitmap));
        }
        catch
        {
            return fallback;
        }

        static Image ModIconImage(BitmapImage bitmap) => new()
        {
            Width = 44,
            Height = 44,
            Source = bitmap,
            Stretch = Stretch.Uniform,
        };
    }

    UIElement RemoteIcon(string url)
    {
        var holder = new Grid { Width = 44, Height = 44 };
        holder.Children.Add(
            new FontIcon
            {
                Glyph = "\uE7FC",
                FontSize = 22,
                Opacity = 0.5,
            }
        );
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == "https")
            holder.Children.Add(
                new Image { Source = new BitmapImage(uri), Stretch = Stretch.Uniform }
            );
        return holder;
    }

    internal void Header(string title, string subtitle)
    {
        PageBackButton.Visibility = page.StartsWith("plugin:", StringComparison.Ordinal) || page
            is "version-settings"
                or "resource-detail"
                or "blueprint-detail"
                or "modpack-export"
                or "frpc"
                or "terracotta"
                or "minecraft-pfp"
                or "datapack-generator"
                or "command-generator" or "banner-designer" or "instance-transfer" or "seed-map" or "developer-ui"
            ? Visibility.Visible
            : Visibility.Collapsed;
        PageHeader.ColumnSpacing = PageBackButton.Visibility == Visibility.Visible ? 10 : 0;
        ToolTipService.SetToolTip(
            PageBackButton,
            Ui(
                page is "resource-detail" or "blueprint-detail" ? "返回列表"
                : page is "frpc" or "terracotta" or "minecraft-pfp" or "datapack-generator" or "command-generator" or "banner-designer" or "instance-transfer" or "seed-map" or "developer-ui" ? "Back to toolbox"
                : "返回主页"
            )
        );
        PageTitle.Text = Ui(title);
        PageSubtitle.Text = Ui(subtitle);
        PageTitle.Visibility = string.IsNullOrWhiteSpace(title)
            ? Visibility.Collapsed
            : Visibility.Visible;
        PageSubtitle.Visibility = string.IsNullOrWhiteSpace(subtitle)
            ? Visibility.Collapsed
            : Visibility.Visible;
        HomeCustomizeButton.Visibility = page == "home" ? Visibility.Visible : Visibility.Collapsed;
        HomeCustomizeButton.Foreground = Brush(lightTheme ? "#41424D" : "#D1D1DC");
        ToolTipService.SetToolTip(
            HomeCustomizeButton,
            homeCustomizeMode ? Ui("Finish customizing") : Ui("Customize home")
        );
    }

    void PageBack_Click(object sender, RoutedEventArgs e)
    {
        if (page is "resource-detail" or "blueprint-detail")
            page = resourceReturnPage;
        else if (page.StartsWith("plugin:", StringComparison.Ordinal) || page is "frpc" or "terracotta" or "minecraft-pfp" or "datapack-generator" or "command-generator" or "banner-designer" or "instance-transfer" or "seed-map" or "developer-ui")
            page = "toolbox";
        else if (page is "modpack-export")
            page = "version-settings";
        else
        {
            page = "home";
            expandedNavigation = "home";
        }
        Render();
    }

    string LoaderCategory(string loader) =>
        loader.ToLowerInvariant() switch
        {
            "fabric" => "Fabric",
            "forge" => "Forge",
            "neoforge" => "NeoForge",
            "optifine" => "OptiFine",
            "quilt" => "Quilt",
            _ => Ui("Vanilla"),
        };

    async Task ImportContent(Instance instance, string type, string? world)
    {
        var picker = new DesktopFileOpenPicker();
        DesktopPicker.Initialize(picker, WindowNative.GetWindowHandle(this));
        picker.FileTypeFilter.Add(type == "mod" ? ".jar" : ".zip");
        var files = await picker.PickMultipleFilesAsync();
        if (files.Count == 0)
            return;
        var game = store.GameDirectory(instance);
        if (type == "resourcepack")
            foreach (var file in files)
                if (!await ConfirmLocalResourcePackAsync(game, instance, file.Path))
                    return;
        await Run(_ =>
        {
            ContentManager.Import(
                store.GameDirectory(instance),
                type,
                world,
                files.Select(f => f.Path)
            );
            return Task.CompletedTask;
        });
        Render();
    }

    void OpenFolder(string path)
    {
        Directory.CreateDirectory(path);
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }
}
