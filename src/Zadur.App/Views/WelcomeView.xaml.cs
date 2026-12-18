using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Zadur.App.Controls;
using Zadur.App.Services;
using Zadur.App.ViewModels;

namespace Zadur.App.Views;

public sealed partial class WelcomeView : UserControl
{
    private bool _listViewMode;

    public event Action? NewBookRequested;
    public event Action? OpenBookRequested;
    public event Action? ImportFolderRequested;
    public event Action? CloneBookRequested;
    public event Action? RestoreBackupRequested;
    public event Action? SampleBookRequested;
    public event Action? TourRequested;
    public event Action? HelpRequested;
    public event Action<BookshelfCard>? OpenCardRequested;
    public event Action<BookshelfCard>? ChooseCoverRequested;
    public event Action<BookshelfCard>? RemoveCoverRequested;
    public event Action<BookshelfCard>? RemoveCardRequested;
    public event Action<BookshelfCard, string>? CoverDropped;

    public WelcomeView()
    {
        InitializeComponent();
        Loaded += (_, _) => RebuildShelves();
    }

    public void RebuildShelves()
    {
        BooksHost.Children.Clear();
        var query = FilterBox?.Text?.Trim() ?? string.Empty;
        var cards = AppViewModel.Shared.ShelfCards
            .Where(c => string.IsNullOrEmpty(query) ||
                        c.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        c.Authors.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        c.Path.Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (cards.Count == 0)
        {
            var empty = new StackPanel
            {
                Spacing = 10,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 48, 0, 48)
            };
            empty.Children.Add(new FontIcon { Glyph = "\uE82D", FontSize = 36, Opacity = 0.45 });
            empty.Children.Add(new TextBlock
            {
                Text = string.IsNullOrEmpty(query)
                    ? "Noch keine Bücher geöffnet"
                    : $"Keine Bücher passend zu „{query}“",
                FontSize = 16,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center
            });
            empty.Children.Add(new TextBlock
            {
                Text = string.IsNullOrEmpty(query)
                    ? "Wähle oben „Neues Buch“, öffne ein vorhandenes .crea-Buch oder schau dir das Beispielbuch an."
                    : "Ändere den Suchbegriff oder öffne ein Buch über „Buch öffnen“.",
                FontSize = 13,
                Opacity = 0.7,
                HorizontalAlignment = HorizontalAlignment.Center
            });
            BooksHost.Children.Add(empty);
            return;
        }

        if (_listViewMode)
        {
            BuildListRows(cards);
        }
        else
        {
            BuildCoverGrid(cards);
        }
    }

    private void BuildCoverGrid(List<BookshelfCard> cards)
    {
        const int perRow = 5;
        for (var i = 0; i < cards.Count; i += perRow)
        {
            var rowPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 22
            };

            for (var j = i; j < Math.Min(i + perRow, cards.Count); j++)
            {
                var ctrl = new BookCoverCard();
                ctrl.SetCard(cards[j]);
                ctrl.OpenRequested += c => OpenCardRequested?.Invoke(c);
                ctrl.ChooseCoverRequested += c => ChooseCoverRequested?.Invoke(c);
                ctrl.RemoveCoverRequested += c => RemoveCoverRequested?.Invoke(c);
                ctrl.RemoveFromShelfRequested += c => RemoveCardRequested?.Invoke(c);
                ctrl.CoverFileDropped += (c, p) => CoverDropped?.Invoke(c, p);
                rowPanel.Children.Add(ctrl);
            }

            BooksHost.Children.Add(rowPanel);
        }
    }

    private void BuildListRows(List<BookshelfCard> cards)
    {
        var list = new StackPanel { Spacing = 6 };
        foreach (var card in cards)
        {
            var c = card;
            var grid = new Grid { ColumnSpacing = 14 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // Mini cover thumbnail (34 x 48)
            var thumb = new Border
            {
                Width = 34,
                Height = 48,
                CornerRadius = new CornerRadius(3),
                BorderThickness = new Thickness(1),
                BorderBrush = (Brush)Application.Current.Resources["ZadurCardBorderBrush"],
                Background = BookArtwork.CreatePaperBrush(c.Title)
            };
            if (c.Exists && !string.IsNullOrEmpty(c.CoverPath) && File.Exists(c.CoverPath))
            {
                var img = new Image { Stretch = Stretch.UniformToFill };
                _ = LoadThumbAsync(img, c.CoverPath);
                thumb.Child = img;
            }
            else
            {
                thumb.Child = new Border
                {
                    Width = 10,
                    Height = 2,
                    Background = (Brush)Application.Current.Resources["ZadurAccentBrush"],
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
            }
            grid.Children.Add(thumb);

            var meta = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
            meta.Children.Add(new TextBlock
            {
                Text = c.Title,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            var sub = string.IsNullOrWhiteSpace(c.Authors) ? c.Path : $"{c.Authors} · {c.Path}";
            meta.Children.Add(new TextBlock
            {
                Text = c.Exists ? sub : $"Nicht gefunden · {c.Path}",
                FontSize = 12,
                Opacity = 0.68,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            Grid.SetColumn(meta, 1);
            grid.Children.Add(meta);

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            if (c.Exists)
            {
                var expBtn = new Button { Padding = new Thickness(8, 5, 8, 5), Content = new FontIcon { Glyph = "\uE838", FontSize = 13 } };
                ToolTipService.SetToolTip(expBtn, "Im Explorer anzeigen");
                expBtn.Click += (_, _) => WindowHelper.OpenInExplorer(c.Path);
                actions.Children.Add(expBtn);
            }
            var remBtn = new Button { Padding = new Thickness(8, 5, 8, 5), Content = new FontIcon { Glyph = "\uE711", FontSize = 12 } };
            ToolTipService.SetToolTip(remBtn, "Aus Liste entfernen");
            remBtn.Click += (_, _) => RemoveCardRequested?.Invoke(c);
            actions.Children.Add(remBtn);
            Grid.SetColumn(actions, 2);
            grid.Children.Add(actions);

            var rowBtn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(12, 8, 12, 8),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(0),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Content = grid
            };
            rowBtn.Click += (_, _) => OpenCardRequested?.Invoke(c);
            list.Children.Add(rowBtn);
        }
        BooksHost.Children.Add(list);
    }

    private static async Task LoadThumbAsync(Image img, string path)
    {
        try
        {
            var bytes = await File.ReadAllBytesAsync(path);
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            await bmp.SetSourceAsync(ms.AsRandomAccessStream());
            img.Source = bmp;
        }
        catch { /* ignore */ }
    }

    private void OnFilterChanged(object sender, TextChangedEventArgs e) => RebuildShelves();

    private void OnViewModeClick(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton tb && tb.Tag is string mode)
        {
            _listViewMode = mode == "list";
            GridModeToggle.IsChecked = !_listViewMode;
            ListModeToggle.IsChecked = _listViewMode;
            RebuildShelves();
        }
    }

    private void OnNewBookClick(object sender, RoutedEventArgs e) => NewBookRequested?.Invoke();
    private void OnOpenBookClick(object sender, RoutedEventArgs e) => OpenBookRequested?.Invoke();
    private void OnImportFolderClick(object sender, RoutedEventArgs e) => ImportFolderRequested?.Invoke();
    private void OnCloneBookClick(object sender, RoutedEventArgs e) => CloneBookRequested?.Invoke();
    private void OnRestoreBackupClick(object sender, RoutedEventArgs e) => RestoreBackupRequested?.Invoke();
    private void OnSampleBookClick(object sender, RoutedEventArgs e) => SampleBookRequested?.Invoke();
    private void OnTourClick(object sender, RoutedEventArgs e) => TourRequested?.Invoke();
    private void OnHelpClick(object sender, RoutedEventArgs e) => HelpRequested?.Invoke();
}
