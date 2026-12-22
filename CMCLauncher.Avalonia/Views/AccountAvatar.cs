// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（partial）：账户头像（Account  Avatar）部分，负责账户头像的展示与相关交互。
//
// Main  window  (partial):  the  account  avatar  part,  responsible  for 
// displaying  the  account  avatar  and  related  interactions.
// ============================================================================

using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;

namespace CMCLauncher.Avalonia.Views;

public sealed partial class MainWindow
{
    // 皮肤服务实例（懒加载），用于下载并缓存 Minecraft 玩家皮肤。
    // Lazily-loaded skin service used to download and cache Minecraft player skins.
    internal MinecraftSkins? avatarSkins;

    // 创建账户头像控件：默认显示占位图标，若为 Microsoft 账户则异步加载
    // 玩家皮肤并渲染为 128x128 头像（禁用插值以保持像素风格）。
    // Creates an account avatar control: shows a placeholder icon by default; for
    // Microsoft accounts it asynchronously loads the player skin and renders a
    // 128x128 avatar (interpolation disabled to preserve the pixel-art style).
    Control AccountAvatar(Account? account, int size = 32)
    {
        // 占位图标：通用用户字形，尺寸随头像大小缩放。
        // Placeholder icon: a generic user glyph scaled to the avatar size.
        var fallback = IconGlyph("\uE7FC", size * .625);
        // 头像容器：固定宽高与圆角，初始子元素为占位图标。
        // Avatar container: fixed width/height and corner radius, initially holding the placeholder icon.
        var holder = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(4),
            Child = fallback,
        };
        // 非 Microsoft 账户或 UUID 无效时直接返回占位头像。
        // Non-Microsoft accounts or invalid UUIDs simply get the placeholder avatar.
        if (account?.Type != "microsoft" || !Guid.TryParse(account.Uuid, out _))
            return holder;
        // 生命周期计数器：每次挂载/卸载递增，用于丢弃过期的异步渲染结果。
        // Lifetime counter: incremented on each attach/detach to discard stale async render results.
        var lifetime = 0;
        // 当前渲染出的头像位图（可写位图），卸载时释放。
        // The currently rendered avatar bitmap (writeable), disposed on detach.
        WriteableBitmap? rendered = null;
        // 挂载到视觉树时开始异步加载皮肤并渲染头像。
        // When attached to the visual tree, start loading the skin and rendering the avatar asynchronously.
        holder.AttachedToVisualTree += async (_, _) =>
        {
            // 记录本次渲染的修订号，异步完成后校验是否仍为最新。
            // Records the revision of this render; validated after the async work completes.
            var revision = ++lifetime;
            try
            {
                // 懒加载皮肤服务，警告日志转发到启动器日志。
                // Lazily loads the skin service, forwarding warnings to the launcher log.
                avatarSkins ??= new MinecraftSkins(
                    session.Core,
                    session.Store.Root,
                    message => session.Log("WARN", message)
                );
                // 获取皮肤 PNG 数据（带校验）。
                // Fetches the skin PNG data (with verification).
                var png = await avatarSkins.Get(account.Uuid, Verifying);
                // 数据为空、结果已过期或控件已卸载时放弃渲染。
                // Aborts rendering when data is null, the result is stale, or the control is detached.
                if (png == null || revision != lifetime || !holder.IsAttachedToVisualTree())
                    return;
                using var input = new MemoryStream(png);
                using var skin = new Bitmap(input);
                var width = skin.PixelSize.Width;
                var height = skin.PixelSize.Height;
                // 校验皮肤尺寸合法性：宽度 64-1024 且为 64 的倍数，
                // 高度等于宽度（64x64）或宽度的一半（64x32）。
                // Validates skin dimensions: width 64-1024 and a multiple of 64,
                // height equal to width (64x64) or half of it (64x32).
                if (
                    width < 64
                    || width > 1024
                    || width % 64 != 0
                    || (height != width && height != width / 2)
                )
                    return;
                // 将皮肤像素拷贝到 BGRA8888 格式的可写位图中。
                // Copies skin pixels into a BGRA8888 writeable bitmap.
                using var converted = new WriteableBitmap(
                    skin.PixelSize,
                    new Vector(96, 96),
                    PixelFormats.Bgra8888,
                    AlphaFormat.Unpremul
                );
                var pixels = new byte[width * height * 4];
                using (var frame = converted.Lock())
                {
                    skin.CopyPixels(frame, AlphaFormat.Unpremul);
                    // 逐行拷贝像素数据（处理行对齐差异）。
                    // Copies pixel data row by row (handling row alignment differences).
                    for (var y = 0; y < height; y++)
                        Marshal.Copy(
                            IntPtr.Add(frame.Address, y * frame.RowBytes),
                            pixels,
                            y * width * 4,
                            width * 4
                        );
                }
                // 后台线程调用原生 PFP 渲染器，将皮肤渲染为 128x128 头像。
                // Calls the native PFP renderer on a background thread to render the skin into a 128x128 avatar.
                var avatar = await Task.Run(() =>
                    MinecraftPfp.Render(
                        pixels,
                        width,
                        height,
                        128,
                        true,
                        0,
                        null,
                        false,
                        false,
                        false,
                        null,
                        0
                    )
                );
                // 渲染完成后再校验一次修订号与挂载状态。
                // Re-validates the revision and attachment state after rendering completes.
                if (revision != lifetime || !holder.IsAttachedToVisualTree())
                    return;
                // 将渲染结果写入新的可写位图。
                // Writes the rendered result into a new writeable bitmap.
                rendered = new WriteableBitmap(
                    new PixelSize(128, 128),
                    new Vector(96, 96),
                    PixelFormats.Bgra8888,
                    AlphaFormat.Unpremul
                );
                using (var frame = rendered.Lock())
                    for (var y = 0; y < 128; y++)
                        Marshal.Copy(
                            avatar,
                            y * 128 * 4,
                            IntPtr.Add(frame.Address, y * frame.RowBytes),
                            128 * 4
                        );
                // 用头像图片替换占位图标，并禁用位图插值保持像素风格。
                // Replaces the placeholder icon with the avatar image and disables bitmap interpolation to keep the pixel style.
                var image = new Image { Source = rendered, Stretch = Stretch.Uniform };
                RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.None);
                holder.Child = image;
            }
            catch (Exception ex)
            {
                // 加载/渲染失败仅记录调试日志，保持占位图标。
                // Load/render failures only log a debug message; the placeholder icon remains.
                session.Log("DEBUG", ex.Message);
            }
        };
        // 从视觉树卸载时：递增生命周期使进行中的渲染失效，恢复占位图标并释放位图。
        // When detached from the visual tree: increments the lifetime to invalidate in-flight renders,
        // restores the placeholder icon and disposes the bitmap.
        holder.DetachedFromVisualTree += (_, _) =>
        {
            lifetime++;
            holder.Child = fallback;
            rendered?.Dispose();
            rendered = null;
        };
        return holder;
    }
}
