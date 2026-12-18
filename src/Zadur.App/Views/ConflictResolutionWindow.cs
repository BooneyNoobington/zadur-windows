using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Zadur.App.Services;
using Zadur.App.ViewModels;
using Zadur.Core.Books;
using Zadur.Core.Model;

namespace Zadur.App.Views;

/// <summary>
/// Full passage-by-passage conflict resolution window (Hauptfassung | Experiment or Dieser PC | Server).
/// Writers never see git conflict markers.
/// </summary>
public sealed class ConflictResolutionWindow : Window
{
    private readonly BookSession _session;
    private readonly StackPanel _listPanel;
    private readonly StackPanel _detailPanel;
    private readonly TextBlock _headerTitle;
    private readonly Button _finishButton;

    private AdoptionState? _adoption;
    private List<MergeConflict> _conflicts = [];
    private readonly MergeDecisions _decisions = new();
    private string? _selectedPath;

    public ConflictResolutionWindow(BookSession session)
    {
        _session = session;
        WindowHelper.ConfigureWindow(this, $"Textstellen klären – {session.Book.Manifest.Title}", 1040, 720);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new Border
        {
            Padding = new Thickness(18, 12, 18, 12),
            Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
            BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
            BorderThickness = new Thickness(0, 0, 0, 1)
        };
        var hGrid = new Grid { ColumnSpacing = 10 };
        hGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        hGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        hGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _headerTitle = new TextBlock { FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var abortBtn = new Button { Content = "Übernahme abbrechen" };
        abortBtn.Click += async (_, _) => await AbortAsync();

        _finishButton = new Button { Content = "Übernahme abschließen", Style = (Style)Application.Current.Resources["AccentButtonStyle"], IsEnabled = false };
        _finishButton.Click += async (_, _) => await FinishAsync();

        Grid.SetColumn(abortBtn, 1);
        Grid.SetColumn(_finishButton, 2);
        hGrid.Children.Add(_headerTitle);
        hGrid.Children.Add(abortBtn);
        hGrid.Children.Add(_finishButton);
        header.Child = hGrid;
        root.Children.Add(header);

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(260) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _listPanel = new StackPanel { Padding = new Thickness(8, 8, 8, 16), Spacing = 4 };
        var leftBorder = new Border
        {
            Background = (Brush)Application.Current.Resources["ZadurSubtlePanelBrush"],
            BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
            BorderThickness = new Thickness(0, 0, 1, 0),
            Child = new ScrollViewer { Content = _listPanel }
        };

        _detailPanel = new StackPanel { Padding = new Thickness(22, 16, 22, 28), Spacing = 16 };
        var rightScroll = new ScrollViewer { Content = _detailPanel };
        Grid.SetColumn(rightScroll, 1);

        body.Children.Add(leftBorder);
        body.Children.Add(rightScroll);
        Grid.SetRow(body, 1);
        root.Children.Add(body);

        Content = root;
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        _adoption = await _session.Book.AdoptionInProgressAsync();
        _conflicts = await _session.Book.CurrentConflictsAsync();

        var leftName = _adoption?.FromServer == true ? "Dieser PC" : "Hauptfassung";
        var rightName = _adoption?.FromServer == true ? "Server" : (_adoption?.Name ?? "Experiment");
        _headerTitle.Text = $"Unterschiede klären: {leftName}  vs.  {rightName} ({_conflicts.Count} offen)";

        _selectedPath ??= _conflicts.FirstOrDefault()?.Path;
        if (_selectedPath is not null && !_conflicts.Any(c => c.Path == _selectedPath))
            _selectedPath = _conflicts.FirstOrDefault()?.Path;

        RebuildList();
        RebuildDetail(leftName, rightName);
        UpdateFinishState();
    }

    private void UpdateFinishState()
    {
        var allDecided = _conflicts.All(c => _decisions.ResolutionFor(c) is not null);
        _finishButton.IsEnabled = allDecided;
    }

    private void RebuildList()
    {
        _listPanel.Children.Clear();
        foreach (var c in _conflicts)
        {
            var path = c.Path;
            var decided = _decisions.ResolutionFor(c) is not null;
            var label = c.SceneId is { } sid ? _session.SceneTitles.GetValueOrDefault(sid, c.Path) : c.Path;
            var btn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(10, 7, 10, 7),
                CornerRadius = new CornerRadius(5),
                BorderThickness = new Thickness(0),
                Background = path == _selectedPath
                    ? (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"]
                    : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Content = new TextBlock
                {
                    Text = (decided ? "✓ " : "● ") + label,
                    FontWeight = path == _selectedPath ? FontWeights.SemiBold : FontWeights.Normal,
                    TextTrimming = TextTrimming.CharacterEllipsis
                }
            };
            btn.Click += (_, _) =>
            {
                _selectedPath = path;
                var leftName = _adoption?.FromServer == true ? "Dieser PC" : "Hauptfassung";
                var rightName = _adoption?.FromServer == true ? "Server" : (_adoption?.Name ?? "Experiment");
                RebuildList();
                RebuildDetail(leftName, rightName);
            };
            _listPanel.Children.Add(btn);
        }
    }

    private void RebuildDetail(string leftName, string rightName)
    {
        _detailPanel.Children.Clear();
        var item = _conflicts.FirstOrDefault(c => c.Path == _selectedPath);
        if (item is null)
        {
            _detailPanel.Children.Add(new TextBlock { Text = "Alle Unterschiede sind geklärt. Klicke oben rechts auf „Übernahme abschließen“.", FontSize = 14 });
            return;
        }

        var display = item.SceneId is { } sid ? _session.SceneTitles.GetValueOrDefault(sid, item.Path) : item.Path;
        _detailPanel.Children.Add(new TextBlock { Text = display, FontSize = 18, FontWeight = FontWeights.SemiBold });

        switch (item.Kind)
        {
            case MergeConflictKind.Text textKind:
                BuildTextConflict(item, textKind, leftName, rightName);
                break;

            case MergeConflictKind.DeletedInMain:
            case MergeConflictKind.DeletedInExperiment:
                BuildDeletionConflict(item, leftName, rightName);
                break;

            case MergeConflictKind.Whole:
                BuildWholeFileConflict(item, leftName, rightName);
                break;
        }
    }

    private void BuildTextConflict(MergeConflict item, MergeConflictKind.Text textKind, string leftName, string rightName)
    {
        if (!_decisions.Passages.TryGetValue(item.Path, out var map))
        {
            map = new Dictionary<int, MergeDecisions.Choice>();
            _decisions.Passages[item.Path] = map;
        }

        var conflictIndex = 0;
        foreach (var seg in textKind.Segments)
        {
            if (seg is ConflictSegment.Same common)
            {
                if (!string.IsNullOrWhiteSpace(common.Text))
                {
                    _detailPanel.Children.Add(new TextBlock
                    {
                        Text = common.Text.Trim(),
                        FontFamily = new FontFamily("Sitka Text, Georgia, serif"),
                        FontSize = 14,
                        Opacity = 0.65,
                        TextWrapping = TextWrapping.Wrap,
                        MaxLines = 4
                    });
                }
            }
            else if (seg is ConflictSegment.Conflict c)
            {
                var idx = conflictIndex++;
                map.TryGetValue(idx, out var currentChoice);

                var card = new Border
                {
                    Padding = new Thickness(14),
                    CornerRadius = new CornerRadius(8),
                    Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
                    BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                    BorderThickness = new Thickness(1)
                };

                var stack = new StackPanel { Spacing = 10 };
                var cols = new Grid { ColumnSpacing = 12 };
                cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var leftBox = SideCard(leftName, c.Main, currentChoice is MergeDecisions.Choice.Main, () =>
                {
                    map[idx] = new MergeDecisions.Choice.Main();
                    RebuildList();
                    RebuildDetail(leftName, rightName);
                    UpdateFinishState();
                });

                var rightBox = SideCard(rightName, c.Experiment, currentChoice is MergeDecisions.Choice.Experiment, () =>
                {
                    map[idx] = new MergeDecisions.Choice.Experiment();
                    RebuildList();
                    RebuildDetail(leftName, rightName);
                    UpdateFinishState();
                });
                Grid.SetColumn(rightBox, 1);

                cols.Children.Add(leftBox);
                cols.Children.Add(rightBox);
                stack.Children.Add(cols);

                // Both / Custom buttons
                var extraRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                var bothBtn = new ToggleButton
                {
                    Content = "Beide nacheinander behalten",
                    IsChecked = currentChoice is MergeDecisions.Choice.Both
                };
                bothBtn.Click += (_, _) =>
                {
                    map[idx] = new MergeDecisions.Choice.Both();
                    RebuildList();
                    RebuildDetail(leftName, rightName);
                    UpdateFinishState();
                };

                var customBtn = new ToggleButton
                {
                    Content = "Selbst formulieren",
                    IsChecked = currentChoice is MergeDecisions.Choice.Custom
                };
                customBtn.Click += (_, _) =>
                {
                    map[idx] = new MergeDecisions.Choice.Custom(c.Main);
                    RebuildList();
                    RebuildDetail(leftName, rightName);
                    UpdateFinishState();
                };

                extraRow.Children.Add(bothBtn);
                extraRow.Children.Add(customBtn);
                stack.Children.Add(extraRow);

                if (currentChoice is MergeDecisions.Choice.Custom custom)
                {
                    var editBox = new TextBox
                    {
                        Header = "Eigene Formulierung",
                        Text = custom.Text,
                        AcceptsReturn = true,
                        TextWrapping = TextWrapping.Wrap,
                        FontFamily = new FontFamily("Sitka Text, Georgia, serif"),
                        MinHeight = 80
                    };
                    editBox.TextChanged += (_, _) =>
                    {
                        map[idx] = new MergeDecisions.Choice.Custom(editBox.Text.Replace("\r\n", "\n"));
                        UpdateFinishState();
                    };
                    stack.Children.Add(editBox);
                }

                card.Child = stack;
                _detailPanel.Children.Add(card);
            }
        }
    }

    private static Border SideCard(string title, string text, bool selected, Action onPick)
    {
        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 13 });
        stack.Children.Add(new TextBlock
        {
            Text = string.IsNullOrEmpty(text) ? "(leer)" : text.TrimEnd('\n'),
            FontFamily = new FontFamily("Sitka Text, Georgia, serif"),
            FontSize = 14.5,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true
        });
        var pickBtn = new ToggleButton { Content = selected ? $"✓ {title} gewählt" : $"{title} nehmen", IsChecked = selected };
        pickBtn.Click += (_, _) => onPick();
        stack.Children.Add(pickBtn);

        return new Border
        {
            Padding = new Thickness(12),
            CornerRadius = new CornerRadius(6),
            Background = (Brush)Application.Current.Resources["ZadurSubtlePanelBrush"],
            BorderBrush = selected
                ? (Brush)Application.Current.Resources["ZadurAccentBrush"]
                : (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
            BorderThickness = new Thickness(selected ? 2 : 1),
            Child = stack
        };
    }

    private void BuildDeletionConflict(MergeConflict item, string leftName, string rightName)
    {
        var msg = item.Kind is MergeConflictKind.DeletedInMain
            ? $"Diese Datei wurde in „{leftName}“ gelöscht, aber in „{rightName}“ bearbeitet."
            : $"Diese Datei wurde in „{rightName}“ gelöscht, aber in „{leftName}“ bearbeitet.";
        _detailPanel.Children.Add(new TextBlock { Text = msg, TextWrapping = TextWrapping.Wrap });

        _decisions.WholeFile.TryGetValue(item.Path, out var cur);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        var keep = new ToggleButton { Content = "Datei behalten", IsChecked = cur is ConflictResolution.Keep };
        keep.Click += (_, _) => { _decisions.WholeFile[item.Path] = new ConflictResolution.Keep(); RebuildList(); RebuildDetail(leftName, rightName); UpdateFinishState(); };

        var del = new ToggleButton { Content = "Datei gelöscht lassen", IsChecked = cur is ConflictResolution.Delete };
        del.Click += (_, _) => { _decisions.WholeFile[item.Path] = new ConflictResolution.Delete(); RebuildList(); RebuildDetail(leftName, rightName); UpdateFinishState(); };

        row.Children.Add(keep);
        row.Children.Add(del);
        _detailPanel.Children.Add(row);
    }

    private void BuildWholeFileConflict(MergeConflict item, string leftName, string rightName)
    {
        _detailPanel.Children.Add(new TextBlock { Text = "Diese Datei wurde auf beiden Seiten geändert und kann nicht zeilenweise gemischt werden.", TextWrapping = TextWrapping.Wrap });
        _decisions.WholeFile.TryGetValue(item.Path, out var cur);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        var ours = new ToggleButton { Content = $"{leftName} behalten", IsChecked = cur is ConflictResolution.Main };
        ours.Click += (_, _) => { _decisions.WholeFile[item.Path] = new ConflictResolution.Main(); RebuildList(); RebuildDetail(leftName, rightName); UpdateFinishState(); };

        var theirs = new ToggleButton { Content = $"{rightName} übernehmen", IsChecked = cur is ConflictResolution.Experiment };
        theirs.Click += (_, _) => { _decisions.WholeFile[item.Path] = new ConflictResolution.Experiment(); RebuildList(); RebuildDetail(leftName, rightName); UpdateFinishState(); };

        row.Children.Add(ours);
        row.Children.Add(theirs);
        _detailPanel.Children.Add(row);
    }

    private async Task FinishAsync()
    {
        try
        {
            foreach (var c in _conflicts)
            {
                var res = _decisions.ResolutionFor(c);
                if (res is null) return;
                await _session.Book.ResolveConflictAsync(c.Path, res);
            }
            await _session.Book.FinishAdoptionAsync();
            await _session.RefreshMetadataAsync();
            if (_session.SelectedSceneId is not null)
                await _session.SelectSceneAsync(_session.SelectedSceneId);
            if (_session.Editor is { IsReady: true } && _session.CurrentScene is not null)
                await _session.Editor.LoadAsync(_session.CurrentScene.Body);
            _session.ShowToast("Übernahme erfolgreich abgeschlossen.");
            Close();
        }
        catch (Exception ex)
        {
            await WindowHelper.ShowMessageAsync(Content.XamlRoot, "Hinweis", ex.Message);
        }
    }

    private async Task AbortAsync()
    {
        if (!await WindowHelper.ConfirmAsync(Content.XamlRoot, "Übernahme abbrechen?", "Alle bisherigen Entscheidungen in diesem Fenster werden verworfen und der vorherige Stand wiederhergestellt.", "Übernahme abbrechen"))
            return;

        await _session.Book.AbortAdoptionAsync();
        await _session.RefreshMetadataAsync();
        if (_session.SelectedSceneId is not null && _session.Editor is { IsReady: true } && _session.CurrentScene is not null)
            await _session.Editor.LoadAsync(_session.CurrentScene.Body);
        _session.ShowToast("Übernahme abgebrochen.");
        Close();
    }
}
