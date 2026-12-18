using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Zadur.App.Services;
using Zadur.App.ViewModels;
using Zadur.Core.Model;

namespace Zadur.App.Controls;

public sealed partial class BookCoverCard : UserControl
{
    public BookshelfCard? Card { get; private set; }

    public event Action<BookshelfCard>? OpenRequested;
    public event Action<BookshelfCard>? ChooseCoverRequested;
    public event Action<BookshelfCard>? RemoveCoverRequested;
    public event Action<BookshelfCard>? RemoveFromShelfRequested;
    public event Action<BookshelfCard, string>? CoverFileDropped;

    public BookCoverCard()
    {
        InitializeComponent();
    }

    public void SetCard(BookshelfCard card)
    {
        Card = card;
        CaptionTitle.Text = card.Title;
        CaptionSubtitle.Text = string.IsNullOrWhiteSpace(card.Authors) ? Path.GetFileName(card.Path) : card.Authors;
        ToolTipService.SetToolTip(CoverButton, card.Path);

        TitlePageGrid.Background = BookArtwork.CreatePaperBrush(card.Title);
        CardTitleText.Text = card.Title;
        CardAuthorText.Text = card.Authors;
        MissingBadge.Visibility = card.Exists ? Visibility.Collapsed : Visibility.Visible;
        Opacity = card.Exists ? 1.0 : 0.65;

        if (card.Exists && !string.IsNullOrEmpty(card.CoverPath) && File.Exists(card.CoverPath))
        {
            _ = LoadCoverImageAsync(card.CoverPath);
        }
        else
        {
            CoverImage.Visibility = Visibility.Collapsed;
            TitlePageGrid.Visibility = Visibility.Visible;
        }
    }

    private async Task LoadCoverImageAsync(string path)
    {
        try
        {
            var bytes = await File.ReadAllBytesAsync(path);
            using var ms = new MemoryStream(bytes);
            var ras = ms.AsRandomAccessStream();
            var bmp = new BitmapImage();
            await bmp.SetSourceAsync(ras);
            CoverImage.Source = bmp;
            CoverImage.Visibility = Visibility.Visible;
            TitlePageGrid.Visibility = Visibility.Collapsed;
        }
        catch
        {
            CoverImage.Visibility = Visibility.Collapsed;
            TitlePageGrid.Visibility = Visibility.Visible;
        }
    }

    private void OnCardClick(object sender, RoutedEventArgs e)
    {
        if (Card is not null)
            OpenRequested?.Invoke(Card);
    }

    private void OnContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (Card is null) return;
        args.Handled = true;
        var card = Card;
        var flyout = new MenuFlyout();

        var openItem = new MenuFlyoutItem { Text = "Öffnen" };
        openItem.IsEnabled = card.Exists;
        openItem.Click += (_, _) => OpenRequested?.Invoke(card);
        flyout.Items.Add(openItem);

        var explorerItem = new MenuFlyoutItem { Text = "Im Explorer anzeigen" };
        explorerItem.IsEnabled = card.Exists;
        explorerItem.Click += (_, _) => WindowHelper.OpenInExplorer(card.Path);
        flyout.Items.Add(explorerItem);

        flyout.Items.Add(new MenuFlyoutSeparator());

        var setCover = new MenuFlyoutItem { Text = "Titelbild wählen …" };
        setCover.IsEnabled = card.Exists;
        setCover.Click += (_, _) => ChooseCoverRequested?.Invoke(card);
        flyout.Items.Add(setCover);

        if (!string.IsNullOrEmpty(card.CoverPath))
        {
            var remCover = new MenuFlyoutItem { Text = "Titelbild entfernen" };
            remCover.Click += (_, _) => RemoveCoverRequested?.Invoke(card);
            flyout.Items.Add(remCover);
        }

        flyout.Items.Add(new MenuFlyoutSeparator());

        var removeList = new MenuFlyoutItem { Text = "Aus der Liste entfernen" };
        removeList.Click += (_, _) => RemoveFromShelfRequested?.Invoke(card);
        flyout.Items.Add(removeList);

        flyout.ShowAt(CoverButton);
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (Card is { Exists: true } && e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "Als Titelbild festlegen";
        }
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (Card is not { Exists: true } || !e.DataView.Contains(StandardDataFormats.StorageItems))
            return;

        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            if (items.FirstOrDefault() is StorageFile file && WindowHelper.IsSupportedCoverFile(file.Path))
                CoverFileDropped?.Invoke(Card, file.Path);
        }
        catch { /* ignore */ }
    }
}
