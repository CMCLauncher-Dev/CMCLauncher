// 玩家名与披风编辑器 / Player name and cape editor
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using System.Runtime.InteropServices.WindowsRuntime;

namespace CMCLauncher.WinUI;

public sealed partial class MainWindow
{
    async Task<Account> ProfileAccount(Account account, CancellationToken ct)
    {
        var current = await auth.Refresh(account, MicrosoftAuth.ConfiguredClientId, ct);
        if (current != account)
        {
            await SaveAccount(current);
        }
        return current;
    }

    async Task EditProfile(Account account, bool rename)
    {
        var title = rename ? "Change player name" : "Change cape";
        var body = new StackPanel { Spacing = 10 };
        var name = new TextBox { Text = account.Name };
        var list = new ListView { MaxHeight = 340 };
        PlayerCape[] capes = [];
        using var lifetime = new CancellationTokenSource();
        if (rename)
        {
            body.Children.Add(name);
            body.Children.Add(Text("Use 3–16 letters (A–Z), digits or underscores."));
            body.Children.Add(Text("You can only change your name once every 30 days."));
        }
        else
        {
            await Run(async ct =>
            {
                account = await ProfileAccount(account, ct);
                capes = await new PlayerProfile(core, account).Capes(ct);
            }, title, showSuccessToast: false, targets: WorkTargets.Accounts);
            if (capes.Length == 0)
            {
                ShowToast(Ui("This account has no capes."));
                return;
            }
            list.Items.Add(Ui("No cape"));
            foreach (var cape in capes)
            {
                var image = new Image { Width = 20, Height = 32 };
                var label = Text(cape.Label(Ui));
                label.VerticalAlignment = VerticalAlignment.Center;
                list.Items.Add(new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Margin = new Thickness(0, 4, 0, 4),
                    Spacing = 10,
                    Children = { image, label },
                });
                _ = PreviewCape(image, cape, lifetime.Token);
            }
            list.SelectedIndex = Array.FindIndex(capes, c => c.Active) + 1;
            body.Children.Add(list);
        }

        var previous = list.SelectedIndex;
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = lightTheme ? ElementTheme.Light : ElementTheme.Dark,
            Title = Ui(title) + " · " + account.Name,
            Content = body,
            PrimaryButtonText = Ui("Apply"),
            CloseButtonText = Ui("Cancel"),
        };
        var accepted = await dialog.ShowAsync() == ContentDialogResult.Primary;
        lifetime.Cancel();
        var newName = name.Text ?? "";
        if (!accepted || (rename ? newName == account.Name : previous == list.SelectedIndex || list.SelectedIndex < 0))
            return;
        var selectedCape = list.SelectedIndex > 0 ? capes[list.SelectedIndex - 1] : null;
        await Run(async ct =>
        {
            var current = await ProfileAccount(account, ct);
            var profile = new PlayerProfile(core, current);
            if (rename)
            {
                await profile.Rename(newName, ct);
                await SaveAccount(current);
            }
            else
                await profile.Equip(selectedCape, ct);
        }, title, targets: WorkTargets.Accounts);
        Render();
    }

    // 裁出披风背面。/ Crop the back panel from the cape atlas.
    async Task PreviewCape(Image image, PlayerCape cape, CancellationToken ct)
    {
        try
        {
            var bytes = await cape.Texture(ct);
            ct.ThrowIfCancellationRequested();
            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream))
            {
                writer.WriteBytes(bytes);
                await writer.StoreAsync();
                writer.DetachStream();
            }
            stream.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(BitmapDecoder.PngDecoderId, stream);
            var transform = new BitmapTransform { Bounds = new BitmapBounds { X = 1, Y = 1, Width = 10, Height = 16 } };
            var pixels = (await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                transform, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage)).DetachPixelData();
            ct.ThrowIfCancellationRequested();
            // 按屏幕物理像素做最近邻缩放，避免系统插值模糊像素边缘。
            // Scale to physical pixels with nearest-neighbor sampling before compositing.
            var scale = Content.XamlRoot.RasterizationScale;
            var width = (int)Math.Round(image.Width * scale);
            var height = (int)Math.Round(image.Height * scale);
            var scaled = new byte[width * height * 4];
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var source = (y * 16 / height * 10 + x * 10 / width) * 4;
                System.Buffer.BlockCopy(pixels, source, scaled, (y * width + x) * 4, 4);
            }
            var bitmap = new WriteableBitmap(width, height);
            using var output = bitmap.PixelBuffer.AsStream();
            output.Write(scaled);
            bitmap.Invalidate();
            image.Source = bitmap;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception)
        {
            ToolTipService.SetToolTip(image, Ui("Preview unavailable"));
        }
    }
}

