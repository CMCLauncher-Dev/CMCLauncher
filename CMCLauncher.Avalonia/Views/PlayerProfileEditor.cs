// 玩家名与披风编辑器 / Player name and cape editor
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace CMCLauncher.Avalonia.Views;

public sealed partial class MainWindow
{
    async Task<Account> ProfileAccount(Account account, CancellationToken ct)
    {
        var current = await new MicrosoftAuth(session.Core).Refresh(account, MicrosoftAuth.ConfiguredClientId, ct);
        if (current != account)
        {
            session.Store.Config.Accounts.RemoveAll(a => a.Key == account.Key);
            session.Store.Config.Accounts.Add(current);
            session.Account = current;
            await session.Save();
        }
        return current;
    }

    async Task EditProfile(Account account, bool rename)
    {
        var title = rename ? "Change player name" : "Change cape";
        var body = new StackPanel { Spacing = 10 };
        var name = new TextBox { Text = account.Name };
        var list = new ListBox { MaxHeight = 340 };
        PlayerCape[] capes = [];
        using var lifetime = new CancellationTokenSource();
        if (rename)
        {
            body.Children.Add(name);
            body.Children.Add(T("Use 3–16 letters (A–Z), digits or underscores."));
            body.Children.Add(T("You can only change your name once every 30 days."));
        }
        else
        {
            if (!await session.Run(title, async ct =>
            {
                account = await ProfileAccount(account, ct);
                capes = await new PlayerProfile(session.Core, account).Capes(ct);
            }, targets: WorkTargets.Accounts))
                return;
            if (capes.Length == 0)
            {
                await Dialog(title, T("This account has no capes."), false);
                return;
            }
            list.Items.Add(Ui("No cape"));
            foreach (var cape in capes)
            {
                var image = new Image { Width = 20, Height = 32 };
                // 保留像素边缘。/ Preserve hard pixel edges.
                RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.None);
                var label = T(cape.Label(Ui));
                label.VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center;
                list.Items.Add(new StackPanel
                {
                    Orientation = global::Avalonia.Layout.Orientation.Horizontal,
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
        var accepted = await Dialog(title, body, true, confirmLabel: Ui("Apply"), requiredSelection: rename ? null : list);
        lifetime.Cancel();
        var newName = name.Text ?? "";
        if (!accepted || (rename ? newName == account.Name : previous == list.SelectedIndex || list.SelectedIndex < 0))
            return;
        var selectedCape = list.SelectedIndex > 0 ? capes[list.SelectedIndex - 1] : null;
        if (await session.Run(title, async ct =>
        {
            var current = await ProfileAccount(account, ct);
            var profile = new PlayerProfile(session.Core, current);
            if (rename)
            {
                await profile.Rename(newName, ct);
                await session.Save();
            }
            else
                await profile.Equip(selectedCape, ct);
        }, targets: WorkTargets.Accounts))
            await Navigate("home");
    }

    // 裁出披风背面。/ Crop the back panel from the cape atlas.
    async Task PreviewCape(Image image, PlayerCape cape, CancellationToken ct)
    {
        try
        {
            var bytes = await cape.Texture(ct);
            ct.ThrowIfCancellationRequested();
            using var stream = new MemoryStream(bytes);
            var bitmap = new Bitmap(stream);
            image.Source = new CroppedBitmap(bitmap, new PixelRect(1, 1, 10, 16));
            ct.Register(bitmap.Dispose);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception)
        {
            ToolTip.SetTip(image, Ui("Preview unavailable"));
        }
    }
}

