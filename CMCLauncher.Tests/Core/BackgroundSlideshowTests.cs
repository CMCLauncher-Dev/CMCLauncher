// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 自动切换背景测试：验证文件夹扫描、间隔范围约束、轮播顺序和回退行为。
//
// Background slideshow tests: verify folder scanning, interval clamping,
// deterministic cycling order, and fallback behavior.
// ============================================================================

using CMCLauncher;

static class BackgroundSlideshowTests
{
    public static void Run(string root, Action<bool, string> check)
    {
        Directory.CreateDirectory(root);
        var folder = Path.Combine(root, "wallpapers");
        Directory.CreateDirectory(folder);

        var imgA = Path.Combine(folder, "a.png");
        var imgB = Path.Combine(folder, "b.JPG");
        var video = Path.Combine(folder, "c.mp4");
        var ignored = Path.Combine(folder, "notes.txt");
        File.WriteAllText(imgA, "a");
        File.WriteAllText(imgB, "b");
        File.WriteAllText(video, "c");
        File.WriteAllText(ignored, "ignore");

        check(
            BackgroundSlideshow.ClampIntervalSeconds(1) == BackgroundSlideshow.MinIntervalSeconds
                && BackgroundSlideshow.ClampIntervalSeconds(120) == 120
                && BackgroundSlideshow.ClampIntervalSeconds(999999)
                    == BackgroundSlideshow.MaxIntervalSeconds,
            "Background slideshow interval is clamped to supported bounds"
        );

        var imagesOnly = BackgroundSlideshow.EnumerateFiles(folder, includeVideos: false);
        var withVideos = BackgroundSlideshow.EnumerateFiles(folder, includeVideos: true);
        check(
            imagesOnly.SequenceEqual([imgA, imgB])
                && withVideos.SequenceEqual([imgA, imgB, video]),
            "Background slideshow enumerates supported images and optional videos in order"
        );

        check(
            BackgroundSlideshow.NextBackground(folder, null, includeVideos: true) == imgA
                && BackgroundSlideshow.NextBackground(folder, imgA, includeVideos: true) == imgB
                && BackgroundSlideshow.NextBackground(folder, imgB, includeVideos: true) == video
                && BackgroundSlideshow.NextBackground(folder, video, includeVideos: true) == imgA,
            "Background slideshow cycles through folder files and wraps around"
        );

        var settings = new Settings
        {
            CustomBackground = Path.Combine(root, "manual.png"),
            AutoSwitchBackground = false,
            AutoSwitchBackgroundFolder = folder,
        };
        check(
            BackgroundSlideshow.ResolveActiveBackground(settings, imgB, includeVideos: true)
                == settings.CustomBackground,
            "Disabled auto-switch preserves manual custom background"
        );

        settings.AutoSwitchBackground = true;
        check(
            BackgroundSlideshow.ResolveActiveBackground(settings, imgB, includeVideos: true) == imgB
                && BackgroundSlideshow.ResolveActiveBackground(settings, null, includeVideos: true)
                    == imgA,
            "Enabled auto-switch keeps valid current image or falls back to first file in folder"
        );

        settings.AutoSwitchBackgroundFolder = Path.Combine(root, "missing-folder");
        check(
            BackgroundSlideshow.ResolveActiveBackground(settings, imgB, includeVideos: true) == null
                && BackgroundSlideshow.NextBackground(
                    settings.AutoSwitchBackgroundFolder,
                    imgB,
                    includeVideos: true
                ) == null,
            "Missing or empty slideshow folder returns null safely"
        );
    }
}
