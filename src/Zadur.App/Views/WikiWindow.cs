using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Zadur.App.Services;
using Zadur.App.ViewModels;
using Zadur.Core.Model;

namespace Zadur.App.Views;

public sealed class WikiPanel : UserControl, IDisposable
{
    private readonly BookSession _session;
    private readonly Func<Window?> _hostWindow;
    private readonly Action? _onJumpToManuscript;
    private readonly TextBox _searchBox;
    private readonly StackPanel _listPanel;
    private readonly StackPanel _editorPanel;
    private string? _selectedId;
    private CancellationTokenSource? _saveCts;

    public WikiPanel(BookSession session, Func<Window?>? hostWindow = null, Action? onJumpToManuscript = null)
    {
        _session = session;
        _hostWindow = hostWindow ?? (() => App.MainWindowInstance);
        _onJumpToManuscript = onJumpToManuscript;

        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(276) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Left pane: Search + Grouped List + Bottom bar
        var leftGrid = new Grid
        {
            BorderBrush = (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"],
            BorderThickness = new Thickness(0, 0, 1, 0)
        };
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _searchBox = new TextBox
        {
            PlaceholderText = "Wiki durchsuchen …",
            Margin = new Thickness(12, 12, 12, 8)
        };
        _searchBox.TextChanged += (_, _) => RebuildList();
        leftGrid.Children.Add(_searchBox);

        _listPanel = new StackPanel { Padding = new Thickness(8, 2, 8, 12), Spacing = 2 };
        var listScroll = new ScrollViewer { Content = _listPanel };
        Grid.SetRow(listScroll, 1);
        leftGrid.Children.Add(listScroll);

        var bottomBar = new Border
        {
            Padding = new Thickness(10, 8, 10, 8),
            BorderBrush = (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"],
            BorderThickness = new Thickness(0, 1, 0, 0)
        };
        var bottomRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };

        var addBtn = new Button { Content = "+ Neu", Padding = new Thickness(10, 4, 10, 4) };
        var addMenu = new MenuFlyout();
        foreach (var kind in Enum.GetValues<WikiKind>())
        {
            var k = kind;
            var item = new MenuFlyoutItem { Text = k.Singular() };
            item.Click += async (_, _) => await CreateEntryFlowAsync(k);
            addMenu.Items.Add(item);
        }
        addBtn.Flyout = addMenu;

        var transferBtn = new Button { Content = "Import/Export", Padding = new Thickness(10, 4, 10, 4) };
        var transferMenu = new MenuFlyout();
        var expItem = new MenuFlyoutItem { Text = "Wiki als ZIP exportieren …" };
        expItem.Click += async (_, _) => await ExportWikiAsync();
        var impZip = new MenuFlyoutItem { Text = "Aus ZIP-Datei importieren …" };
        impZip.Click += async (_, _) => await ImportWikiZipAsync();
        var impBook = new MenuFlyoutItem { Text = "Aus anderem Buch-Ordner importieren …" };
        impBook.Click += async (_, _) => await ImportWikiFolderAsync();
        transferMenu.Items.Add(expItem);
        transferMenu.Items.Add(new MenuFlyoutSeparator());
        transferMenu.Items.Add(impZip);
        transferMenu.Items.Add(impBook);
        transferBtn.Flyout = transferMenu;

        bottomRow.Children.Add(addBtn);
        bottomRow.Children.Add(transferBtn);
        bottomBar.Child = bottomRow;
        Grid.SetRow(bottomBar, 2);
        leftGrid.Children.Add(bottomBar);

        // Right pane: Entry editor
        _editorPanel = new StackPanel { Padding = new Thickness(24, 18, 24, 28), Spacing = 14, MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left };
        var editorScroll = new ScrollViewer { Content = _editorPanel };
        Grid.SetColumn(editorScroll, 1);

        root.Children.Add(leftGrid);
        root.Children.Add(editorScroll);
        Content = root;

        _session.WikiChanged += OnWikiChanged;

        _selectedId = _session.WikiEntries.FirstOrDefault()?.Id;
        RebuildList();
        RebuildEditor();
    }

    public void Dispose()
    {
        _saveCts?.Cancel();
        _session.WikiChanged -= OnWikiChanged;
    }

    public void SelectEntry(string entryId)
    {
        _selectedId = entryId;
        RebuildList();
        RebuildEditor();
    }

    private void OnWikiChanged()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            RebuildList();
            if (_selectedId is null || !_session.WikiEntries.Any(w => w.Id == _selectedId))
                _selectedId = _session.WikiEntries.FirstOrDefault()?.Id;
        });
    }

    private void RebuildList()
    {
        _listPanel.Children.Clear();
        var q = _searchBox.Text.Trim();
        var entries = _session.WikiEntries.Where(e =>
            string.IsNullOrEmpty(q) ||
            e.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            e.Aliases.Any(a => a.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
            e.Body.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

        if (entries.Count == 0)
        {
            _listPanel.Children.Add(new TextBlock
            {
                Text = string.IsNullOrEmpty(q) ? "Noch keine Einträge. Über „+ Neu“ legst du Figuren, Orte, Begriffe oder Notizen an." : "Keine Treffer.",
                FontSize = 12.5,
                Opacity = 0.65,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(8, 12, 8, 8)
            });
            return;
        }

        foreach (var kind in Enum.GetValues<WikiKind>())
        {
            var group = entries.Where(e => e.Kind == kind).ToList();
            if (group.Count == 0) continue;

            _listPanel.Children.Add(new TextBlock
            {
                Text = kind.Plural().ToUpperInvariant(),
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Opacity = 0.58,
                Margin = new Thickness(8, 10, 8, 3)
            });

            foreach (var entry in group)
            {
                var id = entry.Id;
                var selected = id == _selectedId;
                var row = new Grid { ColumnSpacing = 8 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.Children.Add(new Border
                {
                    Width = 3,
                    Height = 16,
                    CornerRadius = new CornerRadius(1.5),
                    Background = selected
                        ? (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"]
                        : new SolidColorBrush(Microsoft.UI.Colors.Transparent)
                });
                var tb = new TextBlock
                {
                    Text = entry.Title,
                    FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                Grid.SetColumn(tb, 1);
                row.Children.Add(tb);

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
                btn.Click += (_, _) => SelectEntry(id);
                _listPanel.Children.Add(btn);
            }
        }
    }

    private void RebuildEditor()
    {
        _editorPanel.Children.Clear();
        var entry = _session.WikiEntries.FirstOrDefault(w => w.Id == _selectedId);
        if (entry is null)
        {
            _editorPanel.Children.Add(new TextBlock
            {
                Text = "Wähle links einen Wiki-Eintrag oder lege einen neuen an.",
                Opacity = 0.65,
                FontSize = 14
            });
            return;
        }

        var topRow = new Grid { ColumnSpacing = 10 };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleBox = new TextBox { Header = "Name / Titel", Text = entry.Title };
        titleBox.TextChanged += (_, _) =>
        {
            entry.Title = titleBox.Text.Trim();
            ScheduleSave(entry);
        };

        var kindCombo = new ComboBox { Header = "Art", HorizontalAlignment = HorizontalAlignment.Stretch };
        var kinds = Enum.GetValues<WikiKind>();
        foreach (var k in kinds) kindCombo.Items.Add(k.Singular());
        kindCombo.SelectedIndex = Array.IndexOf(kinds, entry.Kind);
        kindCombo.SelectionChanged += (_, _) =>
        {
            if (kindCombo.SelectedIndex >= 0 && kinds[kindCombo.SelectedIndex] != entry.Kind)
            {
                entry.Kind = kinds[kindCombo.SelectedIndex];
                SaveImmediately(entry);
                RebuildList();
            }
        };

        var delBtn = new Button { Content = "Löschen", VerticalAlignment = VerticalAlignment.Bottom };
        delBtn.Click += async (_, _) =>
        {
            if (await WindowHelper.ConfirmAsync(XamlRoot, "Eintrag löschen?", $"„{entry.Title}“ wirklich aus dem Wiki entfernen?", "Löschen"))
            {
                _session.Book.Wiki.Delete(entry);
                await _session.ReloadWikiAsync();
                _selectedId = _session.WikiEntries.FirstOrDefault()?.Id;
                RebuildList();
                RebuildEditor();
            }
        };

        Grid.SetColumn(kindCombo, 1);
        Grid.SetColumn(delBtn, 2);
        topRow.Children.Add(titleBox);
        topRow.Children.Add(kindCombo);
        topRow.Children.Add(delBtn);
        _editorPanel.Children.Add(topRow);

        var aliasGrid = new Grid { ColumnSpacing = 12 };
        aliasGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        aliasGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var aliasesBox = new TextBox
        {
            Header = "Andere Namen / Spitznamen (mit Komma)",
            Text = string.Join(", ", entry.Aliases),
            PlaceholderText = "z. B. Kapitän, Der Alte"
        };
        aliasesBox.TextChanged += (_, _) =>
        {
            entry.Aliases = Manifest.ParseList(aliasesBox.Text);
            ScheduleSave(entry);
        };

        var notMeantBox = new TextBox
        {
            Header = "Nicht gemeint (Verwechslungen ausschließen)",
            Text = string.Join(", ", entry.NotMeant),
            PlaceholderText = "z. B. Andreas (bei Eintrag Andrea)"
        };
        notMeantBox.TextChanged += (_, _) =>
        {
            entry.NotMeant = Manifest.ParseList(notMeantBox.Text);
            ScheduleSave(entry);
        };

        Grid.SetColumn(notMeantBox, 1);
        aliasGrid.Children.Add(aliasesBox);
        aliasGrid.Children.Add(notMeantBox);
        _editorPanel.Children.Add(aliasGrid);

        var factsHeader = new Grid();
        factsHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        factsHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        factsHeader.Children.Add(new TextBlock { Text = "Steckbrief / Fakten", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        var addFact = new Button { Content = "+ Faktum", Padding = new Thickness(10, 3, 10, 3), FontSize = 12 };
        addFact.Click += async (_, _) =>
        {
            var key = await WindowHelper.PromptTextAsync(XamlRoot, "Neues Faktum", "Feldname (z. B. Beruf, Alter, Wohnort):", "", "z. B. Beruf", "Hinzufügen");
            if (string.IsNullOrWhiteSpace(key)) return;
            entry.Facts.Add(new Fact(key.Trim(), ""));
            SaveImmediately(entry);
            RebuildEditor();
        };
        Grid.SetColumn(addFact, 1);
        factsHeader.Children.Add(addFact);
        _editorPanel.Children.Add(factsHeader);

        for (var i = 0; i < entry.Facts.Count; i++)
        {
            var idx = i;
            var fact = entry.Facts[i];
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            row.Children.Add(new TextBlock
            {
                Text = fact.Key,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            });

            var valBox = new TextBox { Text = fact.Value, PlaceholderText = "Wert (oder [[Wiki-Name]])" };
            valBox.TextChanged += (_, _) =>
            {
                entry.Facts[idx] = new Fact(fact.Key, valBox.Text.Trim());
                ScheduleSave(entry);
            };
            Grid.SetColumn(valBox, 1);
            row.Children.Add(valBox);

            var rem = new Button { Content = "✕", Padding = new Thickness(7, 3, 7, 3) };
            rem.Click += (_, _) =>
            {
                entry.Facts.RemoveAt(idx);
                SaveImmediately(entry);
                RebuildEditor();
            };
            Grid.SetColumn(rem, 2);
            row.Children.Add(rem);

            _editorPanel.Children.Add(row);

            if (fact.LinkedTitle is { } targetName &&
                _session.WikiEntries.FirstOrDefault(w => w.Names.Any(n => string.Equals(n, targetName, StringComparison.OrdinalIgnoreCase))) is { } linked)
            {
                var linkId = linked.Id;
                var jump = new HyperlinkButton { Content = $"→ {linked.Title}", Padding = new Thickness(158, 0, 0, 0), FontSize = 12 };
                jump.Click += (_, _) => SelectEntry(linkId);
                _editorPanel.Children.Add(jump);
            }
        }

        var bodyBox = new TextBox
        {
            Header = "Notizen",
            Text = entry.Body,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Sitka Text, Georgia, serif"),
            FontSize = 15,
            MinHeight = 200
        };
        bodyBox.TextChanged += (_, _) =>
        {
            entry.Body = bodyBox.Text.Replace("\r\n", "\n").Replace("\r", "\n");
            ScheduleSave(entry);
        };
        _editorPanel.Children.Add(bodyBox);

        var appearances = _session.Book.Wiki.Appearances(
            entry,
            _session.Book.Manifest.TextIds,
            id => { try { return _session.Book.ReadScene(id).Body; } catch { return null; } },
            _session.WikiEntries);

        _editorPanel.Children.Add(new TextBlock
        {
            Text = appearances.Count == 0 ? "Kommt noch in keiner Szene vor." : $"Kommt vor in ({appearances.Count} {(appearances.Count == 1 ? "Szene" : "Szenen")})",
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 6, 0, 0)
        });

        var chips = new StackPanel { Spacing = 4 };
        foreach (var (sceneId, count) in appearances)
        {
            var sid = sceneId;
            var sTitle = _session.SceneTitles.GetValueOrDefault(sid, sid);
            var btn = new HyperlinkButton
            {
                Content = $"{sTitle} ({count}×)",
                Padding = new Thickness(0),
                FontSize = 13
            };
            btn.Click += async (_, _) =>
            {
                await _session.SelectSceneAsync(sid);
                var body = _session.CurrentScene?.Body ?? "";
                var hit = _session.Book.Wiki.FirstMention(entry, body, _session.WikiEntries);
                if (hit is not null && _session.Editor is { IsReady: true })
                    await _session.Editor.SelectAsync(hit.Value.Start, hit.Value.Start + hit.Value.Length);
                if (_onJumpToManuscript is not null) _onJumpToManuscript();
                else App.MainWindowInstance?.Activate();
            };
            chips.Children.Add(btn);
        }
        _editorPanel.Children.Add(chips);
    }

    private void ScheduleSave(WikiEntry entry)
    {
        _saveCts?.Cancel();
        _saveCts = new CancellationTokenSource();
        var ct = _saveCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(600, ct);
                _session.Book.Wiki.Save(entry);
                await _session.ReloadWikiAsync();
            }
            catch (OperationCanceledException) { }
        }, ct);
    }

    private void SaveImmediately(WikiEntry entry)
    {
        _saveCts?.Cancel();
        _session.Book.Wiki.Save(entry);
        _ = _session.ReloadWikiAsync();
    }

    private async Task CreateEntryFlowAsync(WikiKind kind)
    {
        var name = await WindowHelper.PromptTextAsync(XamlRoot, $"Neue {kind.Singular()}", "Name:", "", $"{kind.Singular()} benennen", "Anlegen");
        if (string.IsNullOrWhiteSpace(name)) return;
        var entry = _session.Book.Wiki.Create(name.Trim(), kind);
        await _session.ReloadWikiAsync();
        SelectEntry(entry.Id);
    }

    private async Task ExportWikiAsync()
    {
        var win = _hostWindow();
        if (win is null) return;
        var zip = await WindowHelper.PickSaveFileAsync(win, $"{_session.Book.Manifest.Title}-Wiki", "ZIP-Archiv", [".zip"]);
        if (zip is null) return;
        try
        {
            _session.Book.ExportWiki(zip);
            await WindowHelper.ShowMessageAsync(XamlRoot, "Wiki exportiert", $"Das Wiki wurde exportiert nach:\n{zip}");
        }
        catch (Exception ex) { await WindowHelper.ShowMessageAsync(XamlRoot, "Hinweis", ex.Message); }
    }

    private async Task ImportWikiZipAsync()
    {
        var win = _hostWindow();
        if (win is null) return;
        var zip = await WindowHelper.PickOpenFileAsync(win, [".zip"]);
        if (zip is null) return;
        await RunWikiImportAsync(zip);
    }

    private async Task ImportWikiFolderAsync()
    {
        var win = _hostWindow();
        if (win is null) return;
        var folder = await WindowHelper.PickFolderAsync(win, "Buch- oder Wiki-Ordner wählen");
        if (folder is null) return;
        await RunWikiImportAsync(folder);
    }

    private async Task RunWikiImportAsync(string source)
    {
        try
        {
            var res = _session.Book.ImportWikiFrom(source);
            await _session.ReloadWikiAsync();
            RebuildList();
            RebuildEditor();
            await WindowHelper.ShowMessageAsync(
                XamlRoot,
                "Wiki importiert",
                $"{res.Added.Count} Einträge übernommen, {res.Skipped.Count} bereits vorhandene übersprungen.");
        }
        catch (Exception ex) { await WindowHelper.ShowMessageAsync(XamlRoot, "Hinweis", ex.Message); }
    }
}

public sealed class WikiWindow : Window
{
    private readonly WikiPanel _panel;

    public WikiWindow(BookSession session)
    {
        WindowHelper.ConfigureWindow(this, $"Wiki – {session.Book.Manifest.Title}", 980, 680);
        _panel = new WikiPanel(session, () => this);
        Content = _panel;
        Closed += (_, _) => _panel.Dispose();
    }

    public void SelectEntry(string entryId) => _panel.SelectEntry(entryId);
}
