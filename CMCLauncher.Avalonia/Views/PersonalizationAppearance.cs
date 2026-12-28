// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（partial）：个性化外观设置部分，提供文字大小、按钮大小等个性化选项。
//
// Main  window  (partial):  the  personalization  appearance  settings, 
// providing  options  such  as  text  size  and  button  size.
// ============================================================================

using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace CMCLauncher.Avalonia.Views;

public sealed partial class MainWindow
{
    const string WinUiTextFont = "Segoe UI Variable Text";
    const string BundledTextFont = "avares://Avalonia.Fonts.Inter/Assets#Inter";
    const string AppearanceFormat = "CMCLauncher.Personalization";

    sealed class TextSize(double original, double applied)
    {
        public double Original { get; } = original;
        public double Applied { get; set; } = applied;
    }

    sealed class ButtonSize(double scale)
    {
        public double Scale { get; set; } = scale;
    }

    readonly ConditionalWeakTable<TextBlock, TextSize> textSizes = new();
    readonly ConditionalWeakTable<Button, ButtonSize> buttonSizes = new();
    double appliedButtonScale = 1;

    void ApplyAppearanceSizing()
    {
        var settings = session.Store.Config.Settings;
        var fontSize = Math.Clamp(settings.UiFontSize, 12, 22);
        var buttonScale = settings.UiButtonScale;
        if (FontSize == fontSize && appliedButtonScale == buttonScale)
            return;

        FontSize = fontSize;
        appliedButtonScale = buttonScale;
        foreach (var visual in this.GetVisualDescendants())
        {
            if (visual is TextBlock text && textSizes.TryGetValue(text, out var textSize)
                && text.FontSize == textSize.Applied)
            {
                text.FontSize = textSize.Applied = textSize.Original * fontSize / 14;
            }
            if (visual is Button button && buttonSizes.TryGetValue(button, out var buttonSize))
            {
                // Explicit dimensions on icon buttons and page-specific controls take precedence.
                var previous = buttonSize.Scale;
                if (button.Padding == new Thickness(12 * previous, 7 * previous))
                    button.Padding = new Thickness(12 * buttonScale, 7 * buttonScale);
                if (button.MinWidth == 84 * previous)
                    button.MinWidth = 84 * buttonScale;
                if (button.MinHeight == 34 * previous)
                    button.MinHeight = 34 * buttonScale;
                buttonSize.Scale = buttonScale;
            }
        }
    }

    static FontFamily AppearanceFont(string? name)
    {
        var installed = FontManager.Current.SystemFonts;
        var family = string.IsNullOrWhiteSpace(name) ? WinUiTextFont : name;
        if (installed.Any(font => string.Equals(font.Name, family, StringComparison.OrdinalIgnoreCase)))
            return new FontFamily(family);
        if (family == WinUiTextFont && installed.Any(font => font.Name == "Segoe UI"))
            return new FontFamily("Segoe UI");
        return new FontFamily(BundledTextFont);
    }

    TextBlock IconGlyph(string glyph, double size) => new()
    {
        Text = glyph,
        FontFamily = new FontFamily("avares://CMCLauncher.Avalonia/assets#CMC Launcher Icons"),
        FontSize = size,
        Foreground = Foreground,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    void ApplyGlassAppearance()
    {
        var settings = session.Store.Config.Settings;
        IReadOnlyList<WindowTransparencyLevel> levels = !settings.MicaEffect
            ? [WindowTransparencyLevel.None]
            : settings.GlassBackgroundBlur
                ? [WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.Blur, WindowTransparencyLevel.Transparent]
                : [WindowTransparencyLevel.Transparent];
        if (!TransparencyLevelHint.SequenceEqual(levels))
            TransparencyLevelHint = levels;
        RefreshGlassSurfaces();
    }

    void RefreshGlassSurfaces()
    {
        var settings = session.Store.Config.Settings;
        var glass = settings.MicaEffect && ActualTransparencyLevel != WindowTransparencyLevel.None;
        var opacity = glass ? Math.Clamp(settings.GlassOpacityPercent, 0, 100) / 100d : 1;
        backgroundBrush.Opacity = opacity;
        sidebarBrush.Opacity = wallpaper.Source != null && !glass ? .2 : opacity;
        sidebarBorderBrush.Opacity = glass ? 0 : wallpaper.Source != null ? .2 : 1;
        wallpaperTint.Color = backgroundBrush.Color;
        wallpaperTint.Opacity = wallpaper.Source == null ? 0 : glass ? opacity : .2;
        cardSurfaceBrush.Opacity = settings.EffectiveCardOpacity(glass) / 100d;
        cardBorderBrush.Color = glass && !settings.ShowGlassCardBorders ? Colors.Transparent : borderBrush.Color;
        aeroHighlight.IsVisible = glass && settings.GlassStyle == "aero";
        aeroHighlight.Opacity = Light ? .55 : .8;
    }

    string? loadedWallpaper;
    DateTime loadedWallpaperWriteTime;
    string? autoWallpaperPath;
    DispatcherTimer? wallpaperSwitchTimer;
    readonly Image wallpaper = new() { Stretch = Stretch.UniformToFill, IsHitTestVisible = false };
    readonly SolidColorBrush wallpaperTint = new(Colors.Transparent);
    readonly SolidColorBrush cardBorderBrush = new();
    readonly SolidColorBrush sidebarBorderBrush = new();
    string? selectedAppearancePreset;

    void SyncWallpaperSlideshow(bool advanceNow = false, bool resetSelection = false)
    {
        var settings = session.Store.Config.Settings;
        if (resetSelection)
            autoWallpaperPath = null;
        if (
            !settings.AutoSwitchBackground
            || string.IsNullOrWhiteSpace(settings.AutoSwitchBackgroundFolder)
        )
        {
            wallpaperSwitchTimer?.Stop();
            return;
        }

        if (advanceNow)
        {
            autoWallpaperPath = BackgroundSlideshow.NextBackground(
                settings.AutoSwitchBackgroundFolder,
                autoWallpaperPath,
                includeVideos: false
            );
        }
        else
        {
            autoWallpaperPath = BackgroundSlideshow.ResolveActiveBackground(
                settings,
                autoWallpaperPath,
                includeVideos: false
            );
        }

        if (wallpaperSwitchTimer == null)
        {
            wallpaperSwitchTimer = new DispatcherTimer();
            wallpaperSwitchTimer.Tick += (_, _) =>
            {
                var currentSettings = session.Store.Config.Settings;
                if (!currentSettings.AutoSwitchBackground)
                {
                    wallpaperSwitchTimer?.Stop();
                    return;
                }
                var next = BackgroundSlideshow.NextBackground(
                    currentSettings.AutoSwitchBackgroundFolder,
                    autoWallpaperPath,
                    includeVideos: false
                );
                if (string.Equals(next, autoWallpaperPath, StringComparison.OrdinalIgnoreCase))
                    return;
                autoWallpaperPath = next;
                RefreshWallpaper();
                RefreshGlassSurfaces();
            };
        }

        var interval = TimeSpan.FromSeconds(
            BackgroundSlideshow.ClampIntervalSeconds(settings.AutoSwitchBackgroundIntervalSeconds)
        );
        var intervalChanged = wallpaperSwitchTimer.Interval != interval;
        if (intervalChanged)
            wallpaperSwitchTimer.Interval = interval;
        if (advanceNow || intervalChanged || !wallpaperSwitchTimer.IsEnabled)
        {
            wallpaperSwitchTimer.Stop();
            wallpaperSwitchTimer.Start();
        }
    }

    void RefreshWallpaper()
    {
        var settings = session.Store.Config.Settings;
        var path = settings.AutoSwitchBackground
            ? (
                autoWallpaperPath = BackgroundSlideshow.ResolveActiveBackground(
                    settings,
                    autoWallpaperPath,
                    includeVideos: false
                )
            )
            : settings.CustomBackground;
        var writeTime = DateTime.MinValue;
        try
        {
            if (!string.IsNullOrWhiteSpace(path))
                writeTime = File.GetLastWriteTimeUtc(path);
            if (string.Equals(loadedWallpaper, path, StringComparison.Ordinal)
                && loadedWallpaperWriteTime == writeTime)
                return;
            SetWallpaper(string.IsNullOrWhiteSpace(path) ? null : new Bitmap(path));
            loadedWallpaper = path;
            loadedWallpaperWriteTime = writeTime;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            SetWallpaper(null);
            loadedWallpaper = path;
            loadedWallpaperWriteTime = writeTime;
            session.Log("WARN", ex.Message);
        }
    }

    void SetWallpaper(Bitmap? image)
    {
        var previous = wallpaper.Source as Bitmap;
        wallpaper.Source = image;
        previous?.Dispose();
    }

    readonly Border aeroHighlight = new()
    {
        IsHitTestVisible = false,
        IsVisible = false,
        Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(153, 255, 255, 255), 0),
                new GradientStop(Color.FromArgb(31, 255, 255, 255), .16),
                new GradientStop(Color.FromArgb(0, 255, 255, 255), .35),
            },
        },
    };

    static CustomAppearancePreset ReadAppearancePreset(string json, string name, IEnumerable<ThemePreset> presets)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("format", out var format) || format.ValueKind != JsonValueKind.String || format.GetString() != AppearanceFormat
            || !root.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var number) || number != 1)
            throw new InvalidDataException("Unsupported personalization preset format.");

        var preset = root.Deserialize<CustomAppearancePreset>(Store.JsonOptions)
            ?? throw new InvalidDataException("Empty personalization preset.");
        preset.Name = name;
        if (preset.Theme is not ("light" or "dark" or "system")
            || !presets.Any(theme => theme.Id == preset.ColorPreset)
            || !ValidScale(preset.UiScale) || !ValidScale(preset.UiButtonScale) || !ValidScale(preset.UiMenuScale)
            || !double.IsFinite(preset.UiFontSize) || preset.UiFontSize is < 12 or > 22
            || string.IsNullOrWhiteSpace(preset.UiFontFamily) || preset.UiFontFamily.Length > 128
            || preset.CardOpacityPercent is < 0 or > 100 || preset.SelectionOpacityPercent is < 0 or > 100
            || !ValidColors(preset.CustomLightColors) || !ValidColors(preset.CustomDarkColors))
            throw new InvalidDataException("Invalid personalization preset values.");
        return preset;

        static bool ValidScale(double scale) => double.IsFinite(scale) && scale is >= .8 and <= 1.5;
        static bool ValidColors(Dictionary<string, string>? colors) =>
            colors is not null && colors.All(pair =>
                pair.Key is ("background" or "sidebar" or "surface" or "text" or "muted" or "border" or "accent")
                && pair.Value is { Length: 7 } && pair.Value[0] == '#' && Color.TryParse(pair.Value, out _));
    }
}