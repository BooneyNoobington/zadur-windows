using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Zadur.App.Services;

namespace Zadur.App.Views;

public sealed class HelpPanel : UserControl
{
    private readonly TextBox _searchBox;
    private readonly StackPanel _navPanel;
    private readonly TextBlock _topicTitle;
    private readonly TextBlock _topicBody;
    private string _selectedId = HelpContent.Topics[0].Id;

    public HelpPanel()
    {
        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(256) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var leftGrid = new Grid
        {
            BorderBrush = (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"],
            BorderThickness = new Thickness(0, 0, 1, 0)
        };
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _searchBox = new TextBox { PlaceholderText = "Hilfe durchsuchen …", Margin = new Thickness(12, 12, 12, 8) };
        _searchBox.TextChanged += (_, _) => RebuildList();
        leftGrid.Children.Add(_searchBox);

        _navPanel = new StackPanel { Padding = new Thickness(8, 0, 8, 14), Spacing = 2 };
        var leftScroll = new ScrollViewer { Content = _navPanel };
        Grid.SetRow(leftScroll, 1);
        leftGrid.Children.Add(leftScroll);

        var rightPanel = new StackPanel { Padding = new Thickness(28, 22, 28, 28), Spacing = 14, MaxWidth = 700, HorizontalAlignment = HorizontalAlignment.Left };
        _topicTitle = new TextBlock { FontSize = 22, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        _topicBody = new TextBlock { FontSize = 14.5, LineHeight = 24, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        rightPanel.Children.Add(_topicTitle);
        rightPanel.Children.Add(_topicBody);

        var rightScroll = new ScrollViewer { Content = rightPanel };
        Grid.SetColumn(rightScroll, 1);

        root.Children.Add(leftGrid);
        root.Children.Add(rightScroll);
        Content = root;

        RebuildList();
        ShowTopic(_selectedId);
    }

    private void RebuildList()
    {
        _navPanel.Children.Clear();
        var q = _searchBox.Text.Trim();
        var matches = HelpContent.Topics.Where(t =>
            string.IsNullOrEmpty(q) ||
            t.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            t.Body.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

        foreach (var topic in matches)
        {
            var id = topic.Id;
            var sel = id == _selectedId;
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(new Border
            {
                Width = 3,
                Height = 16,
                CornerRadius = new CornerRadius(1.5),
                Background = sel
                    ? (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"]
                    : new SolidColorBrush(Microsoft.UI.Colors.Transparent)
            });
            var tb = new TextBlock { Text = topic.Title, FontWeight = sel ? FontWeights.SemiBold : FontWeights.Normal };
            Grid.SetColumn(tb, 1);
            row.Children.Add(tb);

            var btn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(6, 7, 10, 7),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(0),
                Background = sel
                    ? (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"]
                    : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Content = row
            };
            btn.Click += (_, _) => ShowTopic(id);
            _navPanel.Children.Add(btn);
        }
    }

    private void ShowTopic(string id)
    {
        _selectedId = id;
        var topic = HelpContent.Topics.FirstOrDefault(t => t.Id == id) ?? HelpContent.Topics[0];
        _topicTitle.Text = topic.Title;
        _topicBody.Text = topic.Body;
        _topicBody.FontFamily = topic.Monospace
            ? new FontFamily("Cascadia Mono, Consolas, monospace")
            : new FontFamily("Segoe UI Variable, Segoe UI, sans-serif");
        RebuildList();
    }
}

public sealed class HelpWindow : Window
{
    public HelpWindow()
    {
        WindowHelper.ConfigureWindow(this, "Zadur-Hilfe", 900, 640);
        Content = new HelpPanel();
    }
}
