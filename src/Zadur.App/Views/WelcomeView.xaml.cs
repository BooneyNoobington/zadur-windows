using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Zadur.App.Controls;
using Zadur.App.ViewModels;

namespace Zadur.App.Views;

public sealed partial class WelcomeView : UserControl
{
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
        ShelvesHost.Children.Clear();
        var cards = AppViewModel.Shared.ShelfCards;

        // Combine book cards + 2 dashed action slots onto rows of 5
        var items = new List<UIElement>();
        foreach (var card in cards)
        {
            var ctrl = new BookCoverCard();
            ctrl.SetCard(card);
            ctrl.OpenRequested += c => OpenCardRequested?.Invoke(c);
            ctrl.ChooseCoverRequested += c => ChooseCoverRequested?.Invoke(c);
            ctrl.RemoveCoverRequested += c => RemoveCoverRequested?.Invoke(c);
            ctrl.RemoveFromShelfRequested += c => RemoveCardRequested?.Invoke(c);
            ctrl.CoverFileDropped += (c, p) => CoverDropped?.Invoke(c, p);
            items.Add(ctrl);
        }

        items.Add(CreateSlotButton("\uE710", "Neues Buch …", "Leeres Buch anlegen", () => NewBookRequested?.Invoke()));
        items.Add(CreateSlotButton("\uE896", "Vom Server holen …", "Buch per SSH / HTTPS klonen", () => CloneBookRequested?.Invoke()));

        const int perRow = 5;
        for (var i = 0; i < items.Count; i += perRow)
        {
            var shelfStack = new StackPanel { Spacing = 0 };
            var rowPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 22,
                Padding = new Thickness(6, 0, 6, 12)
            };

            for (var j = i; j < Math.Min(i + perRow, items.Count); j++)
                rowPanel.Children.Add(items[j]);

            shelfStack.Children.Add(rowPanel);

            // Warm wooden shelf edge beneath each row
            shelfStack.Children.Add(new Border
            {
                Height = 6,
                CornerRadius = new CornerRadius(3),
                Background = (Brush)Application.Current.Resources["ZadurShelfWoodBrush"],
                Opacity = 0.72
            });

            ShelvesHost.Children.Add(shelfStack);
        }
    }

    private UIElement CreateSlotButton(string glyph, string title, string subtitle, Action click)
    {
        var inner = new StackPanel
        {
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(12)
        };
        inner.Children.Add(new FontIcon
        {
            Glyph = glyph,
            FontSize = 26,
            Foreground = (Brush)Application.Current.Resources["ZadurWarmAmberBrush"]
        });
        inner.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        });
        inner.Children.Add(new TextBlock
        {
            Text = subtitle,
            FontSize = 11.5,
            Opacity = 0.7,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        });

        var btn = new Button
        {
            Width = 154,
            Height = 224,
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1.5),
            Content = inner,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent)
        };
        btn.Click += (_, _) => click();

        var wrapper = new StackPanel { Width = 154, Spacing = 8 };
        wrapper.Children.Add(btn);
        wrapper.Children.Add(new TextBlock { Text = " ", FontSize = 13 });
        return wrapper;
    }

    private void OnOpenBookClick(object sender, RoutedEventArgs e) => OpenBookRequested?.Invoke();
    private void OnImportFolderClick(object sender, RoutedEventArgs e) => ImportFolderRequested?.Invoke();
    private void OnRestoreBackupClick(object sender, RoutedEventArgs e) => RestoreBackupRequested?.Invoke();
    private void OnSampleBookClick(object sender, RoutedEventArgs e) => SampleBookRequested?.Invoke();
    private void OnTourClick(object sender, RoutedEventArgs e) => TourRequested?.Invoke();
    private void OnHelpClick(object sender, RoutedEventArgs e) => HelpRequested?.Invoke();
}
