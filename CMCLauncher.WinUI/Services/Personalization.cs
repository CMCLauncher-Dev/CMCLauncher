// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（partial）：个性化设置部分，提供透明度、强调色、窗口合成等个性化能力及相关类型。
//
// Main  window  (partial):  the  personalization  part,  providing
// personalization  capabilities  such  as  transparency,  accent  color,  and
// window  composition,  plus  related  types.
// ============================================================================

using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Win32;
using Windows.Storage.Pickers;
using WinRT;
using WinRT.Interop;

namespace CMCLauncher.WinUI;

public sealed partial class MainWindow
{
    const string DefaultFontFamily = "Segoe UI Variable Text";

    // 界面为中文时，把常见中文字体族名显示为中文名；键为字体族名，值为中文显示名。
    static readonly Dictionary<string, string> ChineseFontDisplayNames = new(
        StringComparer.OrdinalIgnoreCase
    )
    {
        ["Microsoft YaHei"] = "微软雅黑",
        ["Microsoft YaHei UI"] = "微软雅黑 UI",
        ["Microsoft YaHei & Microsoft YaHei UI"] = "微软雅黑 / 微软雅黑 UI",
        ["Microsoft JhengHei"] = "微软正黑体",
        ["Microsoft JhengHei UI"] = "微软正黑体",
        ["SimSun"] = "宋体",
        ["NSimSun"] = "新宋体",
        ["SimHei"] = "黑体",
        ["KaiTi"] = "楷体",
        ["FangSong"] = "仿宋",
        ["DengXian"] = "等线",
        ["YouYuan"] = "幼圆",
    };

    // 当前为中文界面时返回中文显示名，否则保持字体族名不变。
    string LocalizedFontName(string family)
    {
        if (
            store.Config.Settings.LauncherLanguage.StartsWith(
                "zh",
                StringComparison.OrdinalIgnoreCase
            ) && ChineseFontDisplayNames.TryGetValue(family.Trim(), out var chinese)
        )
            return chinese;
        return family;
    }

    // 把下拉框里的显示名反查回字体族名（用于存入 UiFontFamily）；未知名称原样返回。
    string FontFamilyForDisplay(string display)
    {
        if (
            store.Config.Settings.LauncherLanguage.StartsWith(
                "zh",
                StringComparison.OrdinalIgnoreCase
            )
        )
        {
            foreach (var pair in ChineseFontDisplayNames)
            {
                if (pair.Value == display)
                    return pair.Key;
            }
        }
        return display;
    }

    // 字体下拉框：每个选项都用对应的真实字体渲染文本，便于直观挑选。
    // 由 BelowComboBox.ItemFontFactory 在项容器上直接应用字体，无需模板或转换器。
    sealed class OriginalAppearance
    {
        public double FontSize,
            Height,
            MinHeight,
            MinWidth;
        public Thickness Padding;
    }

    // 按原生 DependencyObject 附加属性保存原始尺寸，每次都从原值缩放。
    // 不能用 ConditionalWeakTable：WinUI 3 的 TextBlock 等控件由原生可视树持有，
    // 托管 RCW 被 GC 回收后重新投影时会变成新对象，弱引用表丢失基线会导致反复缩放（字号越缩越小）。
    // 附加属性随原生对象释放，既不会丢失基线也不会泄漏内存。
    static readonly DependencyProperty OriginalAppearanceProperty =
        DependencyProperty.RegisterAttached(
            "OriginalAppearance",
            typeof(object),
            typeof(MainWindow),
            new PropertyMetadata(null)
        );

    static void SetOriginalAppearance(DependencyObject element, OriginalAppearance appearance) =>
        element.SetValue(OriginalAppearanceProperty, appearance);

    static OriginalAppearance GetOrCreateOriginalAppearance(
        DependencyObject element,
        Func<OriginalAppearance> factory
    )
    {
        if (element.GetValue(OriginalAppearanceProperty) is OriginalAppearance existing)
            return existing;
        var created = factory();
        element.SetValue(OriginalAppearanceProperty, created);
        return created;
    }

    // 遍历页面持有的内容，包括抽屉 Pane；无需进入每个原生控件的内部模板。
    internal static IEnumerable<DependencyObject> AppearanceElements(DependencyObject node)
    {
        yield return node;
        IEnumerable<DependencyObject> children = node switch
        {
            Panel panel => panel.Children,
            Border { Child: { } child } => new[] { child },
            SplitView split => new[] { split.Content, split.Pane }.OfType<DependencyObject>(),
            ScrollViewer { Content: DependencyObject content } => new[] { content },
            Frame { Content: DependencyObject content } => new[] { content },
            Page { Content: DependencyObject content } => new[] { content },
            ContentControl { Content: DependencyObject content } => new[] { content },
            _ => [],
        };
        foreach (var child in children)
        foreach (var descendant in AppearanceElements(child))
            yield return descendant;
    }

    bool startupGlassSuspended;
    Microsoft.UI.Dispatching.DispatcherQueueTimer? backdropUnlockTimer;
    bool GlassActive => store.Config.Settings.MicaEffect && !startupGlassSuspended;

    void InitializeVisibleBackdrop(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated)
            return;
        Activated -= InitializeVisibleBackdrop;
        if (!store.Config.Settings.MicaEffect || Verifying)
            return;
        startupGlassSuspended = true;
        ApplyBackdrop(false);
        ApplyTheme();
        CompositionTarget.Rendering += CompleteVisibleBackdrop;
        Closed += (_, _) => CompositionTarget.Rendering -= CompleteVisibleBackdrop;
        // 兜底：若首次渲染回调被延迟（窗口失焦/无合成活动），超时后强制恢复玻璃，
        // 避免启动挂起永久停留在不透明白底上，让透明度设置始终生效。
        backdropUnlockTimer = DispatcherQueue.CreateTimer();
        backdropUnlockTimer.Interval = TimeSpan.FromMilliseconds(500);
        backdropUnlockTimer.Tick += (_, _) => CompleteVisibleBackdrop(null, null!);
        backdropUnlockTimer.Start();
        Closed += (_, _) => backdropUnlockTimer?.Stop();
    }

    void CompleteVisibleBackdrop(object? sender, object args)
    {
        CompositionTarget.Rendering -= CompleteVisibleBackdrop;
        backdropUnlockTimer?.Stop();
        DispatcherQueue.TryEnqueue(
            Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
            () =>
            {
                if (Content == null)
                    return;
                startupGlassSuspended = false;
                ApplyBackdrop(GlassActive);
                ApplyTheme();
            }
        );
    }

    void ApplyBackdrop(bool glass)
    {
        if (Content == null)
            return;
        UpdateClientFrame(glass && !startupGlassSuspended);
        // CI 验证无交互会话，跳过透明样式处理。
        if (Verifying)
            return;
        // 该窗口是 WS_EX_LAYERED 分层透明窗口，系统背景材质（Mica/Acrylic）
        // 在分层合成路径下会退化成不透明白底，因此始终保持 TransparentBackdrop，
        // 真正的背景模糊交由 DWM 的 AccentPolicy 在分层窗口上合成。
        if (SystemBackdrop is not TransparentBackdrop)
            SystemBackdrop = new TransparentBackdrop();
        ApplyWindowBlur(glass && store.Config.Settings.GlassBackgroundBlur);
    }

    // 背景模糊与卡片不透明度相互独立：模糊由 DWM 对窗口背后内容做 AcrylicBlurBehind，
    // 卡片表面的半透明（GlassOpacityPercent）始终叠加在模糊之上由 UI 单独控制。
    // 着色色值使用低 Alpha 的 Win7 Aero 水蓝，让模糊与桌面之间浮现浅色玻璃层次。
    void ApplyWindowBlur(bool blur)
    {
        var hWnd = WindowNative.GetWindowHandle(this);
        var policy = new AccentPolicy
        {
            AccentState = blur ? AccentState.ACCENT_ENABLE_ACRYLICBLURBEHIND : AccentState.ACCENT_DISABLED,
            AccentFlags = 0,
            GradientColor = blur ? 0x59E0EEF8u : 0,
            AnimationId = 0,
        };
        var size = Marshal.SizeOf<AccentPolicy>();
        var pointer = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(policy, pointer, false);
            var data = new WindowCompositionAttributeData
            {
                Attribute = WCA_ACCENT_POLICY,
                Data = pointer,
                SizeOfData = size,
            };
            SetWindowCompositionAttribute(hWnd, ref data);
        }
        finally
        {
            Marshal.FreeHGlobal(pointer);
        }
    }

    enum AccentState
    {
        ACCENT_DISABLED = 0,
        ACCENT_ENABLE_GRADIENT = 1,
        ACCENT_ENABLE_TRANSPARENTGRADIENT = 2,
        ACCENT_ENABLE_BLURBEHIND = 3,
        ACCENT_ENABLE_ACRYLICBLURBEHIND = 4,
        ACCENT_ENABLE_HOSTBACKDROP = 5,
    }

    [StructLayout(LayoutKind.Sequential)]
    struct AccentPolicy
    {
        public AccentState AccentState;
        public uint AccentFlags;
        public uint GradientColor;
        public uint AnimationId;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WindowCompositionAttributeData
    {
        public int Attribute;
        public IntPtr Data;
        public int SizeOfData;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool SetWindowCompositionAttribute(
        IntPtr hWnd,
        ref WindowCompositionAttributeData data
    );

    const int WCA_ACCENT_POLICY = 19;

    // 继承 SystemBackdrop，但不附加任何系统背景材质（不创建 Mica/Acrylic 控制器）。
    // 这一版本的 Windows App SDK 不再分派 CompositionBackdropController，
    // SystemBackdrop 基类的 OnTargetConnected 无返回值；回调保持空实现，
    // 合成器因此不会为窗口绘制不透明底色，配合各面板/卡片完全透明背景即成纯透明窗口。
    sealed class TransparentBackdrop : SystemBackdrop
    {
        protected override void OnTargetConnected(
            ICompositionSupportsSystemBackdrop connectedTarget,
            XamlRoot xamlRoot
        ) { }

        protected override void OnTargetDisconnected(
            ICompositionSupportsSystemBackdrop connectedTarget
        ) { }
    }

    bool personalizationQueued;

    // 同一批控件加载时只需刷新一次窗口外观。
    // Controls loaded together need only one window appearance refresh.
    void QueuePersonalization()
    {
        if (personalizationQueued)
            return;
        personalizationQueued = DispatcherQueue.TryEnqueue(() =>
        {
            personalizationQueued = false;
            if (!updateLifetime.IsCancellationRequested)
                ApplyPersonalization();
        });
    }

    void ApplyPersonalization()
    {
        if (Content == null)
            return;
        var settings = store.Config.Settings;
        ApplyBackdrop(settings.MicaEffect);
        ScrollBarAppearance.Show = settings.ShowScrollBars;
        SidebarToggle.Visibility = settings.ShowSidebarToggle ? Visibility.Visible : Visibility.Collapsed;
        var scale = double.IsFinite(settings.UiScale) ? Math.Clamp(settings.UiScale, .8, 1.5) : 1;
        var buttonScale = double.IsFinite(settings.UiButtonScale)
            ? Math.Clamp(settings.UiButtonScale, .8, 1.5)
            : 1;
        var menuScale = double.IsFinite(settings.UiMenuScale)
            ? Math.Clamp(settings.UiMenuScale, .8, 1.5)
            : 1;
        var fontScale =
            (double.IsFinite(settings.UiFontSize) ? Math.Clamp(settings.UiFontSize, 12, 22) : 14)
            / 14;
        sidebarScale = Math.Max(menuScale, fontScale);
        var family = new FontFamily(
            string.IsNullOrWhiteSpace(settings.UiFontFamily)
                ? DefaultFontFamily
                : settings.UiFontFamily
        );
        var elements = AppearanceElements(Content).ToArray();
        // Capture original sizes before applying inherited control fonts.
        foreach (var element in elements)
        {
            if (element is TextBlock t)
            {
                GetOrCreateOriginalAppearance(t, () => new() { FontSize = t.FontSize });
            }
            else if (element is Control c)
            {
                // Lazy content may reach personalization before its theme template is applied.
                // Read themed defaults before storing local size and padding overrides.
                c.ApplyTemplate();
                GetOrCreateOriginalAppearance(
                    c,
                    () =>
                        new()
                        {
                            FontSize = c.FontSize,
                            Height = c.Height,
                            MinHeight = c.MinHeight,
                            MinWidth = c.MinWidth,
                            Padding = c.Padding,
                        }
                );
            }
        }
        foreach (var element in elements)
        {
            if (
                element is TextBlock text
                && !text.FontFamily.Source.Contains("Icons", StringComparison.OrdinalIgnoreCase)
            )
            {
                var original = GetOrCreateOriginalAppearance(
                    text,
                    () => new() { FontSize = text.FontSize }
                );
                text.FontSize = original.FontSize * fontScale;
                text.FontFamily = family;
            }
            else if (
                element is Control control
                && control is not (Frame or Page or ScrollViewer)
                && !control.FontFamily.Source.Contains("Icons", StringComparison.OrdinalIgnoreCase)
            )
            {
                var original = GetOrCreateOriginalAppearance(
                    control,
                    () =>
                        new()
                        {
                            FontSize = control.FontSize,
                            Height = control.Height,
                            MinHeight = control.MinHeight,
                            MinWidth = control.MinWidth,
                            Padding = control.Padding,
                        }
                );
                control.FontSize = original.FontSize * fontScale;
                control.FontFamily = family;
                if (
                    control
                    is Button
                        or ComboBox
                        or TextBox
                        or PasswordBox
                        or NumberBox
                        or ToggleSwitch
                )
                {
                    var controlScale =
                        navigationButtons.Values.Contains(control) ? menuScale
                        : control is Button ? buttonScale
                        : scale;
                    // Sidebar controls own their padding in both layout states. A baseline
                    // captured while expanded would otherwise clip their icons when collapsed.
                    if (control != SidebarToggle && control != TaskManagerButton &&
                        !(control is Button { Tag: string route } &&
                            route.StartsWith("root:", StringComparison.Ordinal)))
                        control.Padding = new Thickness(
                            original.Padding.Left * controlScale,
                            original.Padding.Top * controlScale,
                            original.Padding.Right * controlScale,
                            original.Padding.Bottom * controlScale
                        );
                    control.MinHeight = original.MinHeight * Math.Max(controlScale, fontScale);
                    control.MinWidth = original.MinWidth * controlScale;
                    if (!double.IsNaN(original.Height))
                        control.Height = original.Height * Math.Max(controlScale, fontScale);
                }
            }
        }
        if (sidebarAnimator == null && Sidebar.Parent is Grid)
            SetSidebarColumnWidth(
                (sidebarCollapsed ? SidebarCollapsedWidth : SidebarExpandedWidth) * sidebarScale
            );
        UpdateTaskDrawerWidth();
    }

    void Personalization()
    {
        // Reopening the page refreshes the preset list without resetting the live wallpaper.
        var colors = ThemeTokens.ColorNames.Keys.Append("CommunityResourcesHeading").ToArray();
        var previousPalette = colors.Select(PaletteColor).ToArray();
        themeCatalog.Reload();
        if (!previousPalette.SequenceEqual(colors.Select(PaletteColor)))
            ApplyTheme(refreshWallpaper: false);
        Header(Ui("Personalization"), "");
        var settings = store.Config.Settings;
        var theme = new BelowComboBox
        {
            Header = Ui("Appearance"),
            ItemsSource = new[] { Ui("Light"), Ui("Dark"), Ui("System") },
            SelectedIndex = settings.Theme switch
            {
                "light" => 0,
                "system" => 2,
                _ => 1,
            },
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        theme.SelectionChanged += async (_, _) =>
        {
            if (syncingAppearanceControls || theme.SelectedIndex < 0)
                return;
            var selection = theme.SelectedIndex switch
            {
                0 => "light",
                2 => "system",
                _ => "dark",
            };
            if (settings.Theme == selection)
                return;
            settings.Theme = selection;
            ApplyTheme(refreshWallpaper: false);
            await SaveAppearance();
        };
        PageBody.Children.Add(
            Card(
                new StackPanel
                {
                    Spacing = 12,
                    Children =
                    {
                        theme,
                        ThemeEditor(() =>
                        {
                            foreach (var control in AppearanceElements(PageBody))
                            {
                                if (
                                    control is ToggleSwitch toggle
                                    && toggle.Tag?.ToString() == "show-scrollbars"
                                )
                                    toggle.IsOn = false;
                                else if (
                                    control is NumberBox number
                                    && number.Header?.ToString() == Ui("Control size / %")
                                )
                                    number.Value = 100;
                                else if (
                                    control is NumberBox buttonNumber
                                    && buttonNumber.Header?.ToString() == Ui("Button size / %")
                                )
                                    buttonNumber.Value = 100;
                                else if (
                                    control is NumberBox menuNumber
                                    && menuNumber.Header?.ToString() == Ui("Menu size / %")
                                )
                                    menuNumber.Value = 100;
                                else if (
                                    control is NumberBox size
                                    && size.Header?.ToString() == Ui("Font size")
                                )
                                    size.Value = 14;
                                else if (
                                    control is ComboBox fontChoice
                                    && fontChoice.Header?.ToString() == Ui("Font family")
                                )
                                    fontChoice.SelectedItem = LocalizedFontName(DefaultFontFamily);
                            }
                        }),
                    },
                }
            )
        );
        var showScrollBars = new ToggleSwitch
        {
            OnContent = Ui("context.settingspage.on"),
            OffContent = Ui("Off"),
            Header = Ui("Show scrollbars"),
            IsOn = settings.ShowScrollBars,
            Tag = "show-scrollbars",
        };
        showScrollBars.Toggled += async (_, _) =>
        {
            // 关键守卫：同步期间忽略控件事件，避免"装载配置 → 控件反写 → 覆盖配置"的循环。
            //
            // syncingAppearanceControls 标志用于区分布局中的两类 Toggled 触发：
            //   1) 真正的用户操作  —— 用户在界面上拨动开关，需要把新值写入配置并持久化；
            //   2) 程序化同步操作  —— 启动装载设置、应用外观预设、恢复设置等场景会主动给
            //      IsOn 赋值（见 presetNames.SelectionChanged 中 syncingAppearanceControls=true
            //      包住的同步块），赋值瞬间控件会再触发一次 Toggled。
            //
            // 若这里不拦截第 2 类触发，程序同步就会被当成用户操作回写配置，出现两个 bug：
            //   - 反馈循环：同步块内逐个写控件时，每次触发又会反写 settings 并再次 ApplyPersonalization，
            //     导致界面反复刷新、甚至把刚同步的过半值存成最终结果；
            //   - 过期值覆盖：启动异步装载时初始 IsOn 是按默认值赋的，若用户还没碰过设置，
            //     该事件会把默认值写回并覆盖磁盘上真正保存过的用户设置。
            //
            // 因此同步期间直接跳过，等 finally 把标志复位后，后续真实的用户操作才会进入写入分支。
            //
            // Critical guard: ignore control events while syncing, to avoid a
            // "load settings -> controls write back -> overwrite settings" loop.
            //
            // The syncingAppearanceControls flag distinguishes two kinds of Toggled
            // triggers in the layout:
            //   1) Genuine user interaction - the user flips the switch in the UI and
            //      the new value must be written to settings and persisted;
            //   2) Programmatic sync - loading settings at startup, applying an
            //      appearance preset, restoring settings, etc. all assign IsOn directly
            //      (see the sync block wrapped in syncingAppearanceControls = true in
            //      presetNames.SelectionChanged); the assignment itself fires Toggled
            //      once more.
            //
            // If the second kind of trigger were not intercepted here, the programmatic
            // sync would be treated as user input and written back to settings, causing
            // two bugs:
            //   - Feedback loop: writing each control inside the sync block re-triggers
            //     the event, which writes settings back and calls ApplyPersonalization
            //     again, refreshing the UI repeatedly and even persisting a half-synced
            //     intermediate value as the final result;
            //   - Stale value overwrite: during async startup loading the initial IsOn
            //     is assigned from defaults; if the user has not touched the setting
            //     yet, this event would write the default back and clobber the user's
            //     real saved value on disk.
            //
            // So during sync we skip outright; once finally resets the flag, subsequent
            // genuine user interactions enter the write branch.
            if (syncingAppearanceControls)
                return;
            settings.ShowScrollBars = showScrollBars.IsOn;
            await SaveAppearance();
        };
        var showSidebarToggle = new ToggleSwitch
        {
            OnContent = Ui("context.settingspage.on"),
            OffContent = Ui("Off"),
            Header = Ui("Show sidebar collapse button"),
            IsOn = settings.ShowSidebarToggle,
            Tag = "show-sidebar-toggle",
        };
        showSidebarToggle.Toggled += async (_, _) =>
        {
            if (syncingAppearanceControls)
                return;
            settings.ShowSidebarToggle = showSidebarToggle.IsOn;
            await SaveAppearance();
        };
        var micaEffect = new ToggleSwitch
        {
            OnContent = Ui("context.settingspage.on"),
            OffContent = Ui("Off"),
            Header = Ui("Liquid glass effect"),
            IsOn = settings.MicaEffect,
            Tag = "mica-effect",
        };
        var glassStyle = new BelowComboBox
        {
            Header = Ui("Glass style"),
            ItemsSource = new[] { Ui("Transparent glass"), Ui("Aero glass (Win7)") },
            SelectedIndex = settings.GlassStyle == "aero" ? 1 : 0,
            Tag = "glass-style",
            Padding = new Thickness(12, 5, 12, 5),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var showGlassCardBorders = new ToggleSwitch
        {
            OnContent = Ui("context.settingspage.on"),
            OffContent = Ui("Off"),
            Header = Ui("Show card borders"),
            IsOn = settings.ShowGlassCardBorders,
            Tag = "show-glass-card-borders",
        };
        string OpacityLabel(int percent) => $"{Ui("Glass opacity / %")} · {percent}%";
        var glassOpacity = new Slider
        {
            Header = OpacityLabel(Math.Clamp(settings.GlassOpacityPercent, 0, 100)),
            Minimum = 0,
            Maximum = 100,
            StepFrequency = 1,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Value = Math.Clamp(settings.GlassOpacityPercent, 0, 100),
        };
        var opacitySaveTimer = DispatcherQueue.CreateTimer();
        opacitySaveTimer.Interval = TimeSpan.FromMilliseconds(250);
        opacitySaveTimer.IsRepeating = false;
        opacitySaveTimer.Tick += async (_, _) => await SaveAppearance(applyPersonalization: false);
        // 拖动滑块时重绘按 50ms 合并，避免每帧重建整幅半透明画刷导致闪屏；
        // 最终值由该计时器落定后立即呈现，滑块松手前不会出现逐帧跳变。
        var appearanceRedrawTimer = DispatcherQueue.CreateTimer();
        appearanceRedrawTimer.Interval = TimeSpan.FromMilliseconds(50);
        appearanceRedrawTimer.IsRepeating = false;
        appearanceRedrawTimer.Tick += (_, _) => ApplyTheme(refreshWallpaper: false);
        Slider SurfaceOpacitySlider(string label, string tag, int value, Action<int> apply)
        {
            var slider = new Slider
            {
                Tag = tag,
                Header = $"{Ui(label)} · {value}%",
                Minimum = 0,
                Maximum = 100,
                StepFrequency = 1,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Value = value,
            };
            slider.ValueChanged += (_, args) =>
            {
                var percent = (int)Math.Round(args.NewValue);
                slider.Header = $"{Ui(label)} · {percent}%";
                if (syncingAppearanceControls)
                    return;
                apply(percent);
                appearanceRedrawTimer.Stop();
                appearanceRedrawTimer.Start();
                opacitySaveTimer.Stop();
                opacitySaveTimer.Start();
            };
            return slider;
        }
        var cardOpacity = SurfaceOpacitySlider("Card opacity / %", "card-opacity",
            settings.EffectiveCardOpacity(settings.MicaEffect), value => settings.CardOpacityPercent = value);
        var selectedOpacity = SurfaceOpacitySlider("Selected item opacity / %", "selected-item-opacity",
            Math.Clamp(settings.SelectionOpacityPercent, 0, 100), value => settings.SelectionOpacityPercent = value);

        void SyncSurfaceOpacity()
        {
            var wasSyncing = syncingAppearanceControls;
            syncingAppearanceControls = true;
            try
            {
                cardOpacity.Value = settings.EffectiveCardOpacity(settings.MicaEffect);
                selectedOpacity.Value = Math.Clamp(settings.SelectionOpacityPercent, 0, 100);
            }
            finally
            {
                syncingAppearanceControls = wasSyncing;
            }
        }

        glassOpacity.ValueChanged += (_, args) =>
        {
            // 与 showScrollBars.Toggled 的守卫同源：同步块会设置 glassOpacity.Value，
            // 用预设中的不透明度还原滑杆，赋值即触发本事件，必须拦截以防把装载值写回配置。
            // !double.IsFinite 额外过滤滑杆暂时产生的 NaN/Infinity（如同步期间布局未稳），
            // 避免把非法数值存进 if. 只有两项都通过后才是真实的用户拖动分支。
            //
            // Same guard as showScrollBars.Toggled: the sync block sets
            // glassOpacity.Value to restore the slider from the preset's opacity, and
            // the assignment fires this event; it must be intercepted so the loaded
            // value is not written back to settings.
            // !double.IsFinite additionally filters transient NaN/Infinity values the
            // slider can produce (e.g. while the layout is still settling during sync),
            // avoiding storing an invalid number in settings. Only when both checks
            // pass is this a genuine user drag.
            if (syncingAppearanceControls || !double.IsFinite(args.NewValue))
                return;
            settings.GlassOpacityPercent = (int)Math.Round(Math.Clamp(args.NewValue, 0, 100));
            glassOpacity.Header = OpacityLabel(settings.GlassOpacityPercent);
            SyncSurfaceOpacity();
            // 与卡面不透明度滑块一致：拖动过程中的重绘合并到 appearanceRedrawTimer，
            // 只在最终值稳定后落定，避免每帧重建半透明画刷引起的闪屏。
            appearanceRedrawTimer.Stop();
            appearanceRedrawTimer.Start();
            opacitySaveTimer.Stop();
            opacitySaveTimer.Start();
        };
        // 背景模糊独立于卡片不透明度：单独控制窗口背后的系统模糊材质。
        var blurBackground = new ToggleSwitch
        {
            OnContent = Ui("context.settingspage.on"),
            OffContent = Ui("Off"),
            Header = Ui("Blur background"),
            IsOn = settings.GlassBackgroundBlur,
            Tag = "glass-background-blur",
        };
        blurBackground.Toggled += async (_, _) =>
        {
            if (syncingAppearanceControls)
                return;
            settings.GlassBackgroundBlur = blurBackground.IsOn;
            try
            {
                ApplyBackdrop(micaEffect.IsOn);
            }
            catch (Exception ex)
            {
                // 系统材质切换不应中断设置保存或背景刷新，记录后回退。
                RuntimeLog.Write("ERROR", $"Glass blur backdrop: {ex}");
            }
            ApplyTheme();
            await SaveAppearance();
        };
        var glassOptions = new Expander
        {
            Header = Ui("Glass settings"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    AppearanceRow(glassStyle, showGlassCardBorders),
                    glassOpacity,
                    blurBackground,
                },
            },
        };
        void RefreshGlassOptions() =>
            glassOptions.Visibility = micaEffect.IsOn ? Visibility.Visible : Visibility.Collapsed;

        micaEffect.Toggled += async (_, _) =>
        {
            if (syncingAppearanceControls)
                return;
            settings.MicaEffect = micaEffect.IsOn;
            SyncSurfaceOpacity();
            if (!micaEffect.IsOn)
                glassOptions.IsExpanded = false;
            RefreshGlassOptions();
            try
            {
                ApplyBackdrop(micaEffect.IsOn);
            }
            catch (Exception ex)
            {
                // 材质切换不应中断设置保存或背景刷新，记录后继续恢复不透明背景。
                RuntimeLog.Write("ERROR", $"Liquid glass backdrop: {ex}");
            }
            finally
            {
                // 无论材质是否切换成功，都用最新设置刷新背景与标题栏颜色。
                ApplyTheme();
                await SaveAppearance();
            }
        };
        glassStyle.SelectionChanged += async (_, _) =>
        {
            if (syncingAppearanceControls || glassStyle.SelectedIndex < 0)
                return;
            var selection = glassStyle.SelectedIndex == 1 ? "aero" : "transparent";
            if (settings.GlassStyle == selection)
                return;
            settings.GlassStyle = selection;
            ApplyTheme(refreshWallpaper: false);
            await SaveAppearance();
        };
        showGlassCardBorders.Toggled += async (_, _) =>
        {
            // 与 showScrollBars.Toggled 的守卫同源：同步块赋值 showGlassCardBorders.IsOn
            // 还原卡片描边开关时触发本事件；跳过程序性触发后，卡片主题重刷(ApplyCardTheme)
            // 只发生在用户真实切换时，避免载入预设瞬间对每张卡片无谓地重复重刷。
            //
            // Same guard as showScrollBars.Toggled: the sync block assigns
            // showGlassCardBorders.IsOn to restore the card-border switch, which fires
            // this event; skipping the programmatic trigger means the card theme
            // refresh (ApplyCardTheme) only happens on a genuine user toggle, avoiding
            // a pointless re-apply to every card the moment a preset is loaded.
            if (syncingAppearanceControls)
                return;
            settings.ShowGlassCardBorders = showGlassCardBorders.IsOn;
            foreach (var card in themeCards.Concat(taskCards))
                ApplyCardTheme(card);
            await SaveAppearance();
        };
        RefreshGlassOptions();
        // 自定义背景图：选择一张本地图片铺在内容区底层。选择后立即应用并保存，
        // 移除按钮恢复为默认主题底色。文件名在当前界面语言下线性显示。
        var backgroundFileName = new TextBlock
        {
            Text = BackgroundLabel(settings.CustomBackground),
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0.8,
        };
        var autoSwitchBackground = new ToggleSwitch
        {
            OnContent = Ui("context.settingspage.on"),
            OffContent = Ui("Off"),
            Header = Ui("Auto-switch background"),
            IsOn = settings.AutoSwitchBackground,
            Tag = "auto-switch-background",
        };
        var autoSwitchFolderText = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(settings.AutoSwitchBackgroundFolder)
                ? Ui("No folder selected")
                : settings.AutoSwitchBackgroundFolder,
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0.8,
        };
        var chooseBackgroundFolder = Action(
            Ui("Choose background folder"),
            async (_, _) =>
            {
                var folder = await Task.FromResult(FolderPickerNative.PickFolder(this));
                if (string.IsNullOrWhiteSpace(folder))
                    return;
                settings.AutoSwitchBackgroundFolder = folder;
                autoSwitchFolderText.Text = folder;
                SyncWallpaperSlideshow(resetSelection: true);
                ApplyTheme();
                await SaveAppearance(applyPersonalization: false);
            }
        );
        var nextBackground = Action(
            Ui("Next background"),
            (_, _) =>
            {
                SyncWallpaperSlideshow(advanceNow: true);
                ApplyTheme();
            }
        );
        var autoSwitchInterval = new NumberBox
        {
            Header = Ui("Switch interval (seconds)"),
            Value = BackgroundSlideshow.ClampIntervalSeconds(
                settings.AutoSwitchBackgroundIntervalSeconds
            ),
            Minimum = BackgroundSlideshow.MinIntervalSeconds,
            Maximum = BackgroundSlideshow.MaxIntervalSeconds,
            SmallChange = 5,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
        };
        autoSwitchInterval.ValueChanged += async (_, _) =>
        {
            if (syncingAppearanceControls || !double.IsFinite(autoSwitchInterval.Value))
                return;
            var clamped = BackgroundSlideshow.ClampIntervalSeconds(
                (int)Math.Round(autoSwitchInterval.Value)
            );
            if (settings.AutoSwitchBackgroundIntervalSeconds == clamped)
                return;
            settings.AutoSwitchBackgroundIntervalSeconds = clamped;
            SyncWallpaperSlideshow();
            await SaveAppearance(applyPersonalization: false);
        };
        var autoSwitchOptions = new StackPanel
        {
            Spacing = 8,
            Visibility = settings.AutoSwitchBackground ? Visibility.Visible : Visibility.Collapsed,
            Children =
            {
                Buttons(chooseBackgroundFolder, nextBackground),
                autoSwitchFolderText,
                autoSwitchInterval,
            },
        };
        autoSwitchBackground.Toggled += async (_, _) =>
        {
            if (syncingAppearanceControls)
                return;
            settings.AutoSwitchBackground = autoSwitchBackground.IsOn;
            autoSwitchOptions.Visibility = settings.AutoSwitchBackground
                ? Visibility.Visible
                : Visibility.Collapsed;
            SyncWallpaperSlideshow();
            ApplyTheme();
            await SaveAppearance(applyPersonalization: false);
        };
        var chooseBackground = Action(
            Ui("Choose background"),
            async (_, _) =>
            {
                var picker = new DesktopFileOpenPicker();
                DesktopPicker.Initialize(picker, WindowNative.GetWindowHandle(this));
                foreach (var ext in BackgroundSlideshow.ImageExtensions)
                    picker.FileTypeFilter.Add(ext);
                foreach (var ext in WallpaperVideoExtensions)
                    picker.FileTypeFilter.Add(ext);
                var file = await picker.PickSingleFileAsync();
                if (file == null)
                    return;
                try
                {
                    settings.CustomBackground = file.Path;
                    if (settings.AutoSwitchBackground)
                    {
                        settings.AutoSwitchBackground = false;
                        syncingAppearanceControls = true;
                        try
                        {
                            autoSwitchBackground.IsOn = false;
                            autoSwitchOptions.Visibility = Visibility.Collapsed;
                        }
                        finally
                        {
                            syncingAppearanceControls = false;
                        }
                        SyncWallpaperSlideshow();
                    }
                    // 强制重载图片源以便切换图片后立刻生效。
                    backgroundFileName.Text = BackgroundLabel(settings.CustomBackground);
                    ApplyTheme();
                    await SaveAppearance();
                }
                catch (Exception ex)
                {
                    await Error(ex);
                }
            }
        );
        var removeBackground = Action(
            Ui("Remove background"),
            async (_, _) =>
            {
                settings.CustomBackground = "";
                backgroundFileName.Text = BackgroundLabel("");
                ApplyTheme();
                await SaveAppearance();
            }
        );
        var backgroundControls = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                Buttons(chooseBackground, removeBackground),
                backgroundFileName,
                autoSwitchBackground,
                autoSwitchOptions,
            },
        };
        var scale = new NumberBox
        {
            Header = Ui("Control size / %"),
            Value = Math.Clamp(settings.UiScale * 100, 80, 150),
            Minimum = 80,
            Maximum = 150,
            SmallChange = 5,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
        };
        var buttonScale = new NumberBox
        {
            Header = Ui("Button size / %"),
            Value = Math.Clamp(settings.UiButtonScale * 100, 80, 150),
            Minimum = 80,
            Maximum = 150,
            SmallChange = 5,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
        };
        var menuScale = new NumberBox
        {
            Header = Ui("Menu size / %"),
            Value = Math.Clamp(settings.UiMenuScale * 100, 80, 150),
            Minimum = 80,
            Maximum = 150,
            SmallChange = 5,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
        };
        var fonts = InstalledFontFamilies(settings.UiFontFamily).ToList();
        if (string.IsNullOrWhiteSpace(settings.UiFontFamily))
            settings.UiFontFamily = DefaultFontFamily;
        var font = new BelowComboBox
        {
            Header = Ui("Font family"),
            ItemsSource = fonts.Select(LocalizedFontName).ToArray(),
            SelectedItem = LocalizedFontName(settings.UiFontFamily),
            MaxDropDownHeight = 360,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            FontFamily = new FontFamily(settings.UiFontFamily),
            ItemFontFactory = display => new FontFamily(FontFamilyForDisplay(display)),
        };
        var fontSize = new NumberBox
        {
            Header = Ui("Font size"),
            Value = Math.Clamp(settings.UiFontSize, 12, 22),
            Minimum = 12,
            Maximum = 22,
            SmallChange = 1,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
        };
        scale.ValueChanged += async (_, _) =>
        {
            if (!double.IsFinite(scale.Value) || scale.Value < 80 || scale.Value > 150)
                return;
            settings.UiScale = scale.Value / 100;
            await SaveAppearance();
        };
        buttonScale.ValueChanged += async (_, _) =>
        {
            if (
                !double.IsFinite(buttonScale.Value)
                || buttonScale.Value < 80
                || buttonScale.Value > 150
            )
                return;
            settings.UiButtonScale = buttonScale.Value / 100;
            await SaveAppearance();
        };
        menuScale.ValueChanged += async (_, _) =>
        {
            if (!double.IsFinite(menuScale.Value) || menuScale.Value < 80 || menuScale.Value > 150)
                return;
            settings.UiMenuScale = menuScale.Value / 100;
            await SaveAppearance();
        };
        font.SelectionChanged += async (_, _) =>
        {
            if (font.SelectedItem is string family && family.Length > 0)
            {
                settings.UiFontFamily = FontFamilyForDisplay(family);
                font.FontFamily = new FontFamily(settings.UiFontFamily);
                await SaveAppearance();
            }
        };
        fontSize.ValueChanged += async (_, _) =>
        {
            if (!double.IsFinite(fontSize.Value) || fontSize.Value < 12 || fontSize.Value > 22)
                return;
            settings.UiFontSize = fontSize.Value;
            await SaveAppearance();
        };
        PageBody.Children.Add(
            Card(
                new StackPanel
                {
                    Spacing = 12,
                    Children =
                    {
                        AppearanceRow(showScrollBars, micaEffect),
                        glassOptions,
                        showSidebarToggle,
                        AppearanceRow(cardOpacity, selectedOpacity),
                        backgroundControls,
                        scale,
                        buttonScale,
                        menuScale,
                        font,
                        fontSize,
                    },
                }
            )
        );
        var presetNames = new BelowComboBox
        {
            Header = Ui("Saved presets"),
            ItemsSource = settings.CustomAppearancePresets.Select(p => p.Name).ToArray(),
            PlaceholderText = Ui("Select a saved preset"),
            MaxDropDownHeight = 260,
            IsEnabled = settings.CustomAppearancePresets.Count > 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var presetName = new TextBox
        {
            PlaceholderText = Ui("Preset name"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var updatingPresetList = false;
        Button deletePreset = null!;
        deletePreset = Action(
            Ui("Delete selected preset"),
            async (sender, _) =>
            {
                if (presetNames.SelectedItem is not string name)
                    return;
                var preset = settings.CustomAppearancePresets.FirstOrDefault(p =>
                    string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)
                );
                if (preset == null)
                    return;
                if (!await ConfirmPop((FrameworkElement)sender, Ui("Delete preset?"), name))
                    return;
                settings.CustomAppearancePresets.Remove(preset);
                updatingPresetList = true;
                presetNames.ItemsSource = settings
                    .CustomAppearancePresets.Select(p => p.Name)
                    .ToArray();
                presetNames.SelectedIndex = -1;
                presetNames.IsEnabled = settings.CustomAppearancePresets.Count > 0;
                updatingPresetList = false;
                await store.Save();
                ShowToast(Ui("Preset deleted") + " · " + name);
                DispatcherQueue.TryEnqueue(() =>
                {
                    deletePreset.IsEnabled =
                        presetNames.SelectedItem is string selectedName
                        && settings.CustomAppearancePresets.Any(p =>
                            string.Equals(p.Name, selectedName, StringComparison.OrdinalIgnoreCase)
                        );
                });
            }
        );
        deletePreset.IsEnabled = false;
        presetNames.SelectionChanged += (_, _) =>
            deletePreset.IsEnabled =
                presetNames.SelectedItem is string selectedName
                && settings.CustomAppearancePresets.Any(p =>
                    string.Equals(p.Name, selectedName, StringComparison.OrdinalIgnoreCase)
                );
        var savePreset = Action(
            Ui("Save current settings as preset"),
            async (_, _) =>
            {
                var name = presetName.Text.Trim();
                if (name.Length == 0)
                    return;
                var preset = settings.CustomAppearancePresets.FirstOrDefault(p =>
                    string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)
                );
                preset ??= new CustomAppearancePreset { Name = name };
                preset.Theme = settings.Theme;
                preset.ColorPreset = settings.ColorPreset;
                preset.ShowScrollBars = settings.ShowScrollBars;
                preset.CardOpacityPercent = settings.EffectiveCardOpacity(settings.MicaEffect);
                preset.SelectionOpacityPercent = settings.SelectionOpacityPercent;
                preset.UiScale = settings.UiScale;
                preset.UiFontFamily = settings.UiFontFamily;
                preset.UiFontSize = settings.UiFontSize;
                preset.UiButtonScale = settings.UiButtonScale;
                preset.UiMenuScale = settings.UiMenuScale;
                preset.CustomLightColors = new(settings.CustomLightColors);
                preset.CustomDarkColors = new(settings.CustomDarkColors);
                if (!settings.CustomAppearancePresets.Contains(preset))
                    settings.CustomAppearancePresets.Add(preset);
                updatingPresetList = true;
                presetNames.ItemsSource = settings
                    .CustomAppearancePresets.Select(p => p.Name)
                    .ToArray();
                presetNames.SelectedIndex = -1;
                presetNames.IsEnabled = true;
                updatingPresetList = false;
                await store.Save();
            }
        );
        var importPreset = Action(
            Ui("Import preset"),
            async (_, _) =>
            {
                var picker = new DesktopFileOpenPicker();
                DesktopPicker.Initialize(picker, WindowNative.GetWindowHandle(this));
                picker.FileTypeFilter.Add(".json");
                var file = await picker.PickSingleFileAsync();
                if (file == null)
                    return;
                try
                {
                    var importName = presetName.Text.Trim();
                    if (importName.Length == 0)
                        importName = Path.GetFileNameWithoutExtension(file.Name);
                    if (importName.Length > 64)
                        importName = importName[..64];
                    var imported = ImportAppearancePreset(
                        await File.ReadAllTextAsync(file.Path),
                        importName
                    );
                    var baseName = imported.Name;
                    for (
                        var suffix = 2;
                        settings.CustomAppearancePresets.Any(p =>
                            string.Equals(p.Name, imported.Name, StringComparison.OrdinalIgnoreCase)
                        );
                        suffix++
                    )
                    {
                        var ending = $" ({suffix})";
                        imported.Name =
                            baseName[..Math.Min(baseName.Length, 64 - ending.Length)] + ending;
                    }
                    settings.CustomAppearancePresets.Add(imported);
                    updatingPresetList = true;
                    presetNames.ItemsSource = settings
                        .CustomAppearancePresets.Select(p => p.Name)
                        .ToArray();
                    presetNames.SelectedIndex = -1;
                    presetNames.IsEnabled = true;
                    updatingPresetList = false;
                    await store.Save();
                    Report(Ui("Preset imported."));
                }
                catch (Exception ex)
                {
                    await Error(ex);
                }
            }
        );
        presetNames.SelectionChanged += async (_, _) =>
        {
            if (updatingPresetList || presetNames.SelectedItem is not string name)
                return;
            var preset = settings.CustomAppearancePresets.FirstOrDefault(p => p.Name == name);
            if (preset == null)
                return;
            presetNames.IsDropDownOpen = false;
            settings.Theme = preset.Theme;
            settings.ColorPreset = preset.ColorPreset;
            settings.ShowScrollBars = preset.ShowScrollBars;
            settings.CardOpacityPercent = preset.CardOpacityPercent ?? settings.CardOpacityPercent;
            settings.SelectionOpacityPercent = preset.SelectionOpacityPercent ?? settings.SelectionOpacityPercent;
            settings.UiScale = preset.UiScale;
            settings.UiButtonScale = preset.UiButtonScale;
            settings.UiMenuScale = preset.UiMenuScale;
            settings.UiFontFamily = preset.UiFontFamily;
            settings.UiFontSize = preset.UiFontSize;
            settings.CustomLightColors = new(preset.CustomLightColors);
            settings.CustomDarkColors = new(preset.CustomDarkColors);
            ApplyTheme();
            ApplyPersonalization();
            try
            {
                await store.Save();
            }
            catch (Exception ex)
            {
                await Error(ex);
                return;
            }
            syncingAppearanceControls = true;
            try
            {
                showScrollBars.IsOn = settings.ShowScrollBars;
                SyncSurfaceOpacity();
                micaEffect.IsOn = settings.MicaEffect;
                glassStyle.SelectedIndex = settings.GlassStyle == "aero" ? 1 : 0;
                showGlassCardBorders.IsOn = settings.ShowGlassCardBorders;
                blurBackground.IsOn = settings.GlassBackgroundBlur;
                RefreshGlassOptions();
                foreach (var control in AppearanceElements(PageBody))
                {
                    if (control is ComboBox combo && combo.Header?.ToString() == Ui("Appearance"))
                        combo.SelectedIndex = settings.Theme switch
                        {
                            "light" => 0,
                            "system" => 2,
                            _ => 1,
                        };
                    else if (
                        control is NumberBox number
                        && number.Header?.ToString() == Ui("Control size / %")
                    )
                        number.Value = settings.UiScale * 100;
                    else if (
                        control is NumberBox buttonNumber
                        && buttonNumber.Header?.ToString() == Ui("Button size / %")
                    )
                        buttonNumber.Value = settings.UiButtonScale * 100;
                    else if (
                        control is NumberBox menuNumber
                        && menuNumber.Header?.ToString() == Ui("Menu size / %")
                    )
                        menuNumber.Value = settings.UiMenuScale * 100;
                    else if (
                        control is NumberBox size
                        && size.Header?.ToString() == Ui("Font size")
                    )
                        size.Value = settings.UiFontSize;
                    else if (
                        control is ComboBox fontChoice
                        && fontChoice.Header?.ToString() == Ui("Font family")
                    )
                    {
                        fontChoice.SelectedItem = LocalizedFontName(settings.UiFontFamily);
                        fontChoice.FontFamily = new FontFamily(settings.UiFontFamily);
                    }
                    else if (
                        control is ComboBox colorPreset
                        && colorPreset.Header?.ToString() == Ui("Preset")
                    )
                        colorPreset.SelectedIndex = ColorPresetIndex(settings.ColorPreset);
                }
            }
            finally
            {
                // 同步块结束后复位标志：此后控件事件再触发才会被视为"用户操作"，
                // 写入 settings 并持久化。复位用 finally 保证无论中间赋值是否抛异常，
                // 标志都不会残留为 true，否则设置页的所有控件将被永久静默。
                //
                // Reset the flag after the sync block: only then are control events
                // treated as "user actions" again, written to settings and persisted.
                // The reset lives in finally so the flag can never be left true if an
                // assignment in between throws; otherwise every control on the settings
                // page would be permanently muted.
                syncingAppearanceControls = false;
            }
        };
        PageBody.Children.Add(
            Card(
                new StackPanel
                {
                    Spacing = 10,
                    Children =
                    {
                        presetNames,
                        presetName,
                        Buttons(savePreset, deletePreset),
                        importPreset,
                    },
                }
            )
        );
        PageBody.Children.Add(
            Action(
                Ui("context.personalization.export_personalization"),
                async (_, _) =>
                {
                    var picker = new DesktopFileSavePicker
                    {
                        SuggestedFileName = "CMCLauncher-personalization",
                    };
                    DesktopPicker.Initialize(picker, WindowNative.GetWindowHandle(this));
                    picker.FileTypeChoices.Add("JSON", [".json"]);
                    var file = await picker.PickSaveFileAsync();
                    if (file == null)
                        return;
                    await File.WriteAllTextAsync(file.Path, AppearanceJson());
                    Report(Ui("context.personalization.personalization_exported"));
                }
            )
        );
    }

    // 合并系统和用户安装字体，同时保留当前名称，避免缺失字体让下拉框丢失选中项。
    static IReadOnlyList<string> InstalledFontFamilies(string current)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Segoe UI Variable Text",
            "Segoe UI",
            "Microsoft YaHei UI",
            "Microsoft YaHei",
            "Consolas",
        };
        if (!string.IsNullOrWhiteSpace(current))
            names.Add(current);
        foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            using var key = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts");
            if (key == null)
                continue;
            foreach (var valueName in key.GetValueNames())
            {
                var family = valueName.Split('(')[0].Trim();
                if (family.Length > 0)
                    names.Add(family);
            }
        }
        return names.OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    // 背景文件名的显示文本：有选择时显示完整路径，"不启用"提示用于空状态。
    string BackgroundLabel(string path) =>
        string.IsNullOrWhiteSpace(path)
            ? Ui("No background selected")
            : Path.GetFileName(path) + " · " + path;

    static Grid AppearanceRow(FrameworkElement left, FrameworkElement right)
    {
        var row = new Grid
        {
            ColumnSpacing = 12,
            ColumnDefinitions = { new(), new() },
            Children = { left, right },
        };
        Grid.SetColumn(right, 1);
        return row;
    }

    async Task SaveAppearance(bool applyPersonalization = true)
    {
        // 同步期间不做持久化与应用：控件反写都被各事件守卫拦下，正常不会走到这里；
        // 此守卫兜住其他仍在同步期触发的保存路径，确保磁盘上始终落盘最新且一致的
        // 用户设置，而不是装载过程中的中间状态。
        //
        // No persistence or application during sync: control write-backs are all
        // intercepted by the per-event guards, so this is normally unreachable; the
        // guard covers any other save path that still fires during sync, ensuring the
        // disk always holds the latest, consistent user settings rather than an
        // intermediate state from the loading process.
        if (syncingAppearanceControls)
            return;
        if (applyPersonalization)
            ApplyPersonalization();
        try
        {
            await store.Save();
        }
        catch (Exception ex)
        {
            await Error(ex);
        }
    }

    string AppearanceJson()
    {
        var s = store.Config.Settings;
        return JsonSerializer.Serialize(
            new
            {
                format = "CMCLauncher.Personalization",
                version = 1,
                s.Theme,
                s.ColorPreset,
                s.CustomLightColors,
                s.CustomDarkColors,
                s.ShowScrollBars,
                s.UiScale,
                s.UiButtonScale,
                s.UiMenuScale,
                s.UiFontFamily,
                s.UiFontSize,
            },
            Store.JsonOptions
        );
    }

    // 导入前检查格式版本和数值范围，不把任意 JSON 当作启动器配置应用。
    CustomAppearancePreset ImportAppearancePreset(string json, string name)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (
            root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("format", out var format)
            || format.ValueKind != JsonValueKind.String || format.GetString() != "CMCLauncher.Personalization"
            || !root.TryGetProperty("version", out var version)
            || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var number) || number != 1
        )
            throw new InvalidDataException("不支持的个性化预设文件格式。");
        var preset =
            JsonSerializer.Deserialize<CustomAppearancePreset>(json, Store.JsonOptions)
            ?? throw new InvalidDataException("预设文件为空。");
        preset.Name = string.IsNullOrWhiteSpace(name) ? "导入的预设" : name.Trim();
        if (preset.Name.Length > 64)
            throw new InvalidDataException("预设名称不能超过 64 个字符。");
        if (
            preset.Theme is not ("light" or "dark" or "system")
            || !ColorPresetIds.Contains(preset.ColorPreset)
        )
            throw new InvalidDataException("预设包含不支持的主题或配色类型。");
        if (
            !ValidScale(preset.UiScale)
            || !ValidScale(preset.UiButtonScale)
            || !ValidScale(preset.UiMenuScale)
            || !double.IsFinite(preset.UiFontSize)
            || preset.UiFontSize is < 12 or > 22
        )
            throw new InvalidDataException("预设中的缩放或字号超出支持范围。");
        if (string.IsNullOrWhiteSpace(preset.UiFontFamily) || preset.UiFontFamily.Length > 128)
            throw new InvalidDataException("预设中的字体名称无效。");
        if (preset.CardOpacityPercent is < 0 or > 100 || preset.SelectionOpacityPercent is < 0 or > 100)
            throw new InvalidDataException("预设中的不透明度必须在 0 到 100 之间。");
        ValidateColors(preset.CustomLightColors);
        ValidateColors(preset.CustomDarkColors);
        return preset;

        static bool ValidScale(double value) => double.IsFinite(value) && value is >= .8 and <= 1.5;
        static void ValidateColors(Dictionary<string, string>? colors)
        {
            if (
                colors == null
                || colors.Count > 7
                || colors.Any(pair =>
                    pair.Key
                        is not (
                            "background"
                            or "sidebar"
                            or "surface"
                            or "text"
                            or "muted"
                            or "border"
                            or "accent"
                        )
                    || !Regex.IsMatch(pair.Value ?? "", "^#[0-9A-Fa-f]{6}$")
                )
            )
                throw new InvalidDataException("预设中的颜色值无效。");
        }
    }
}
