using System.ComponentModel;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Zadur.App.Services;
using Zadur.App.ViewModels;
using Zadur.Core.Model;

namespace Zadur.App.Views;

public sealed class SpellingPanel : UserControl, IDisposable
{
    private readonly BookSession _session;
    private readonly Action? _onJumpToManuscript;
    private readonly StackPanel _listPanel;
    private readonly StackPanel _detailPanel;
    private readonly TextBlock _statusText;
    private string? _selectedWord;

    public SpellingPanel(BookSession session, Action? onJumpToManuscript = null)
    {
        _session = session;
        _onJumpToManuscript = onJumpToManuscript;

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new Border
        {
            Padding = new Thickness(20, 11, 20, 11),
            BorderBrush = (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"],
            BorderThickness = new Thickness(0, 0, 0, 1)
        };
        var hGrid = new Grid();
        hGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        hGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var hStack = new StackPanel { Spacing = 2 };
        hStack.Children.Add(new TextBlock { Text = "Rechtschreibung im ganzen Buch", FontSize = 16, FontWeight = FontWeights.SemiBold });
        _statusText = new TextBlock { FontSize = 12, Opacity = 0.7, Text = "Prüfe das Buch …" };
        hStack.Children.Add(_statusText);

        var recheckBtn = new Button { Content = "Neu prüfen", VerticalAlignment = VerticalAlignment.Center };
        recheckBtn.Click += async (_, _) => await RunReviewAsync();
        Grid.SetColumn(recheckBtn, 1);

        hGrid.Children.Add(hStack);
        hGrid.Children.Add(recheckBtn);
        header.Child = hGrid;
        root.Children.Add(header);

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(270) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _listPanel = new StackPanel { Padding = new Thickness(8, 8, 8, 16), Spacing = 2 };
        var leftBorder = new Border
        {
            BorderBrush = (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"],
            BorderThickness = new Thickness(0, 0, 1, 0),
            Child = new ScrollViewer { Content = _listPanel }
        };

        _detailPanel = new StackPanel { Padding = new Thickness(22, 16, 22, 24), Spacing = 14 };
        var rightScroll = new ScrollViewer { Content = _detailPanel };
        Grid.SetColumn(rightScroll, 1);

        body.Children.Add(leftBorder);
        body.Children.Add(rightScroll);
        Grid.SetRow(body, 1);
        root.Children.Add(body);

        Content = root;

        _session.PropertyChanged += OnSessionChanged;
        _ = RunReviewAsync();
    }

    public void Dispose() => _session.PropertyChanged -= OnSessionChanged;

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(BookSession.SpellingReview) or nameof(BookSession.IsReviewingSpelling))
            DispatcherQueue.TryEnqueue(Refresh);
    }

    private async Task RunReviewAsync()
    {
        await _session.ReviewWholeBookSpellingAsync();
        Refresh();
    }

    private void Refresh()
    {
        _listPanel.Children.Clear();
        _detailPanel.Children.Clear();

        if (_session.IsReviewingSpelling)
        {
            _statusText.Text = "Prüfe alle Szenen mit dem Windows-Wörterbuch …";
            return;
        }

        if (!_session.SpellChecker.IsAvailable)
        {
            _statusText.Text = $"Für „{_session.Book.Manifest.Language}“ ist kein Windows-Wörterbuch installiert.";
            _detailPanel.Children.Add(new TextBlock
            {
                Text = "Installiere das gewünschte Sprachpaket unter Windows-Einstellungen → Zeit und Sprache → Sprache und Region.",
                TextWrapping = TextWrapping.Wrap,
                Opacity = 0.75
            });
            return;
        }

        var issues = _session.SpellingReview.Issues;
        _statusText.Text = issues.Count == 0
            ? $"Keine unbekannten Wörter gefunden (Windows-Wörterbuch: {_session.SpellChecker.Language})."
            : $"{issues.Count} auffällige Wörter / Hinweise im Buch ({_session.SpellChecker.Language})";

        if (issues.Count == 0)
        {
            _detailPanel.Children.Add(new TextBlock
            {
                Text = "Alles in Ordnung – im gesamten Manuskript wurden keine unbekannten Wörter gefunden.",
                FontSize = 14,
                Opacity = 0.75
            });
            return;
        }

        if (_selectedWord is null || !issues.Any(i => i.Word == _selectedWord))
            _selectedWord = issues[0].Word;

        foreach (var issue in issues)
        {
            var w = issue.Word;
            var selected = w == _selectedWord;
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            row.Children.Add(new Border
            {
                Width = 3,
                Height = 16,
                CornerRadius = new CornerRadius(1.5),
                Background = selected
                    ? (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"]
                    : new SolidColorBrush(Microsoft.UI.Colors.Transparent)
            });

            var wordTb = new TextBlock
            {
                Text = issue.Word,
                FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = issue.Reason is not null
                    ? new SolidColorBrush(Color.FromArgb(255, 29, 78, 216))
                    : null,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(wordTb, 1);
            row.Children.Add(wordTb);

            var cnt = new TextBlock { Text = $"{issue.Occurrences.Count}×", FontSize = 11.5, Opacity = 0.65 };
            Grid.SetColumn(cnt, 2);
            row.Children.Add(cnt);

            var btn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(6, 6, 10, 6),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(0),
                Background = selected
                    ? (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"]
                    : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Content = row
            };
            btn.Click += (_, _) => { _selectedWord = w; Refresh(); };
            _listPanel.Children.Add(btn);
        }

        var current = issues.FirstOrDefault(i => i.Word == _selectedWord);
        if (current is not null)
            BuildDetail(current);
    }

    private void BuildDetail(SpellingIssue issue)
    {
        _detailPanel.Children.Add(new TextBlock { Text = issue.Word, FontSize = 22, FontWeight = FontWeights.SemiBold });
        _detailPanel.Children.Add(new TextBlock
        {
            Text = issue.Reason is not null ? $"{issue.Frequency} · Hinweis: {issue.Reason}" : issue.Frequency,
            FontSize = 13,
            Opacity = 0.72
        });

        var guesses = issue.Suggestion is not null
            ? new List<string> { issue.Suggestion }
            : _session.SpellChecker.Guesses(issue.Word, max: 6);

        if (guesses.Count > 0)
        {
            _detailPanel.Children.Add(new TextBlock { Text = "Überall ersetzen durch:", FontWeight = FontWeights.SemiBold, FontSize = 13 });
            var wrap = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            foreach (var g in guesses)
            {
                var suggestion = g;
                var b = new Button { Content = suggestion, FontWeight = FontWeights.SemiBold };
                b.Click += async (_, _) => await _session.ReplaceSpellingIssueEverywhereAsync(issue, suggestion);
                wrap.Children.Add(b);
            }
            _detailPanel.Children.Add(wrap);
        }

        var customRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var customBox = new TextBox { PlaceholderText = "Eigene Schreibweise …", Width = 220 };
        var customBtn = new Button { Content = "Überall ersetzen" };
        customBtn.Click += async (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(customBox.Text))
                await _session.ReplaceSpellingIssueEverywhereAsync(issue, customBox.Text.Trim());
        };
        customRow.Children.Add(customBox);
        customRow.Children.Add(customBtn);
        _detailPanel.Children.Add(customRow);

        var actionRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var allowBtn = new Button { Content = "Für dieses Buch erlauben" };
        allowBtn.Click += (_, _) => _session.AllowWord(issue.Word);

        var ignoreBtn = new Button { Content = "Für diese Sitzung ignorieren" };
        ignoreBtn.Click += (_, _) => _session.IgnoreWord(issue.Word);

        var learnBtn = new Button { Content = "Ins Windows-Wörterbuch" };
        learnBtn.Click += (_, _) => _session.LearnWord(issue.Word);

        actionRow.Children.Add(allowBtn);
        actionRow.Children.Add(ignoreBtn);
        actionRow.Children.Add(learnBtn);
        _detailPanel.Children.Add(actionRow);

        _detailPanel.Children.Add(new TextBlock { Text = "Fundstellen", FontWeight = FontWeights.SemiBold, FontSize = 13, Margin = new Thickness(0, 6, 0, 0) });

        var redBrush = new SolidColorBrush(Color.FromArgb(255, 185, 28, 28));
        foreach (var occ in issue.Occurrences.Take(50))
        {
            var o = occ;
            var sTitle = _session.SceneTitles.GetValueOrDefault(o.SceneId, o.SceneId);

            var rtb = new RichTextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13.5, IsTextSelectionEnabled = false };
            var p = new Paragraph();
            p.Inlines.Add(new Run { Text = o.Excerpt.Before });
            p.Inlines.Add(new Run { Text = issue.Word, Foreground = redBrush, FontWeight = FontWeights.Bold });
            p.Inlines.Add(new Run { Text = o.Excerpt.After });
            rtb.Blocks.Add(p);

            var cardContent = new StackPanel { Spacing = 3 };
            cardContent.Children.Add(new TextBlock { Text = sTitle, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Opacity = 0.7 });
            cardContent.Children.Add(rtb);

            var btn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(12, 8, 12, 8),
                CornerRadius = new CornerRadius(6),
                Content = cardContent
            };
            btn.Click += async (_, _) =>
            {
                await _session.SelectSceneAsync(o.SceneId);
                if (_session.Editor is { IsReady: true })
                    await _session.Editor.SelectAsync(o.Range.Start, o.Range.End);
                if (_onJumpToManuscript is not null) _onJumpToManuscript();
                else App.MainWindowInstance?.Activate();
            };
            _detailPanel.Children.Add(btn);
        }
    }
}

public sealed class SpellingWindow : Window
{
    private readonly SpellingPanel _panel;

    public SpellingWindow(BookSession session)
    {
        WindowHelper.ConfigureWindow(this, $"Rechtschreibung – {session.Book.Manifest.Title}", 920, 660);
        _panel = new SpellingPanel(session);
        Content = _panel;
        Closed += (_, _) => _panel.Dispose();
    }
}
