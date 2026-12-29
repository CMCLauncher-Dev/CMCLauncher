// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 主窗口（partial）：关于页面部分，展示启动器信息与致谢。
//
// Main  window  (partial):  the  about  page,  showing  launcher  information 
// and  acknowledgements.
// ============================================================================

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace CMCLauncher.WinUI;

public sealed partial class MainWindow
{
    void AboutPage()
    {
        Header(Ui("About"), "");
        var identity = new Grid { ColumnSpacing = 18 };
        identity.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        identity.ColumnDefinitions.Add(
            new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }
        );
        identity.Children.Add(
            new Image
            {
                Source = new BitmapImage(
                    new Uri(Path.Combine(AppContext.BaseDirectory, "assets", "cmc-logo.png"))
                ),
                Width = 72,
                Height = 72,
                VerticalAlignment = VerticalAlignment.Top,
            }
        );
        var details = new StackPanel { Spacing = 8 };
        details.Children.Add(Text("CMCLauncher", 24, true));
        details.Children.Add(Text("A fast, modern Minecraft launcher.", 13));
        var version = LauncherBuildInfo.IsRelease
            ? LauncherUpdates.CurrentVersion
            : Ui("In dev");
        var build = LauncherBuildInfo.IsRelease ? Ui("Release build") : Ui("Development build");
        details.Children.Add(Text(Labeled("Version", version), 13, selectable: true));
        details.Children.Add(Text(Labeled("Build", build), 13, selectable: true));
        details.Children.Add(Text(Labeled("Build time", LauncherBuildInfo.BuildTime), 12));
        details.Children.Add(Text(Labeled("Commit", LauncherBuildInfo.GitCommit), 12));
        details.Children.Add(Text(Labeled("License", Ui("GNU AGPL v3")), 12));
        var copyInfo = string.Join(
            Environment.NewLine,
            $"{Ui("Version")}: {version}",
            $"{Ui("Build")}: {build}",
            $"{Ui("Build time")}: {LauncherBuildInfo.BuildTime}",
            $"{Ui("Commit")}: {LauncherBuildInfo.GitCommit}"
        );
        var copyButton = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                Children =
                {
                    new FontIcon { Glyph = "\uE8C8", FontSize = 12 },
                    new TextBlock { Text = Ui("Copy details") },
                },
            },
            FontSize = 12,
            Padding = new Thickness(8, 2, 8, 2),
            MinHeight = 0,
            MinWidth = 0,
            CornerRadius = new CornerRadius(5),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(copyButton, Ui("Copy details"));
        AutomationProperties.SetName(copyButton, Ui("Copy details"));
        copyButton.Click += async (_, _) =>
        {
            try
            {
                if (!DesktopClipboard.TrySetText(
                    WinRT.Interop.WindowNative.GetWindowHandle(this),
                    copyInfo,
                    out var failure
                ))
                    throw new IOException(failure);
                ShowToast(Ui("Copied"));
            }
            catch (Exception ex)
            {
                await Error(ex);
            }
        };
        var github = new HyperlinkButton
        {
            Content = Ui("Project repository"),
            NavigateUri = new Uri("https://github.com/CMCLauncher-Dev/CMCLauncher"),
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        github.FontSize = 12;
        var links = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        links.Children.Add(copyButton);
        links.Children.Add(github);
        links.Children.Add(
            new HyperlinkButton
            {
                Content = Ui("Report an issue"),
                NavigateUri = new Uri(
                    "https://github.com/CMCLauncher-Dev/CMCLauncher/issues/new/choose"
                ),
                Padding = new Thickness(0),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
            }
        );
        details.Children.Add(links);
        Grid.SetColumn(details, 1);
        identity.Children.Add(details);
        PageBody.Children.Add(Card(identity));
        PageBody.Children.Add(ReleaseNotesCard());
        PageBody.Children.Add(BuildLauncherUpdateSettings());
        PageBody.Children.Add(
            AcknowledgementCards(
                Ui("Contributors"),
                AboutAcknowledgements.Contributors,
                true
            )
        );
        PageBody.Children.Add(
            AcknowledgementCards(
                Ui("Open-source projects and services"),
                AboutAcknowledgements.Projects,
                false
            )
        );
    }

    Border ReleaseNotesCard()
    {
        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(Text("Release notes", 18, true));
        body.Children.Add(Text("What's new in this version", 14, true));
        body.Children.Add(Text("This version's updates", 13));
        body.Children.Add(Text("Upgrade notes", 14, true));
        body.Children.Add(Text("Version upgrade notes", 13));
        return Card(body);
    }

    Border AcknowledgementCards(string title, IReadOnlyList<Acknowledgement> entries, bool compact)
    {
        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(Text(title, 18, true));
        var cards = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        var columns = compact ? 4 : 3;
        for (var i = 0; i < columns; i++)
            cards.ColumnDefinitions.Add(
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }
            );
        for (var i = 0; i < entries.Count; i++)
        {
            if (i % columns == 0)
                cards.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var entry = entries[i];
            var content = new Grid { ColumnSpacing = 8, MinHeight = compact ? 24 : 30 };
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            content.ColumnDefinitions.Add(
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }
            );
            content.Children.Add(
                new Image
                {
                    Source = new BitmapImage(
                        new Uri(
                            Path.Combine(AppContext.BaseDirectory, "assets", "about", entry.Image)
                        )
                    ),
                    Width = compact ? 24 : 28,
                    Height = compact ? 24 : 28,
                }
            );
            var label = Text("", 14, true);
            label.Text = entry.Name;
            label.TextWrapping = TextWrapping.NoWrap;
            label.TextTrimming = TextTrimming.CharacterEllipsis;
            label.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(label, 1);
            content.Children.Add(label);
            var link = new HyperlinkButton
            {
                Content = content,
                NavigateUri = new Uri(entry.Url),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(0),
            };
            ToolTipService.SetToolTip(link, entry.Name);
            var card = CreateCard(link, new Thickness(8, 6, 8, 6), 5);
            Grid.SetRow(card, i / columns);
            Grid.SetColumn(card, i % columns);
            cards.Children.Add(card);
        }
        body.Children.Add(cards);
        return Card(body);
    }

    string Labeled(string label, string value) => Ui(label) + "  " + value;
}