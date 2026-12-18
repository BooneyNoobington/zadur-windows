using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Zadur.App.Services;
using Zadur.App.ViewModels;
using Zadur.Core.Model;

namespace Zadur.App.Views;

public enum InspectorTargetKind
{
    Scene,
    Chapter,
    Part,
    Book
}

public sealed record InspectorTarget(InspectorTargetKind Kind, string? Id = null);

public sealed partial class NavigatorPane : UserControl
{
    private BookSession? _session;
    private readonly HashSet<string> _collapsedIds = new(StringComparer.Ordinal);

    public event Action<InspectorTarget>? TargetSelected;

    public NavigatorPane()
    {
        InitializeComponent();
        PopulateAddMenu(AddMenuFlyout);
    }

    public void BindSession(BookSession? session)
    {
        _session = session;
        Rebuild();
    }

    public void Rebuild()
    {
        TreePanel.Children.Clear();
        if (_session is null)
        {
            BookTitleText.Text = string.Empty;
            BookWordSummary.Text = string.Empty;
            return;
        }

        var manifest = _session.Book.Manifest;
        BookTitleText.Text = manifest.Title;
        BookWordSummary.Text = $"{_session.TotalBookWords:N0} Wörter · {manifest.Chapters.Count} Kapitel";

        // 1. Front matter (Buchanfang)
        if (manifest.Front.Count > 0)
        {
            TreePanel.Children.Add(SectionHeading("Buchanfang"));
            foreach (var page in manifest.Front)
                TreePanel.Children.Add(BuildPageRow(page));
        }

        // 2. Story structure (Parts + Chapters + Scenes)
        var chapterIndex = 0;
        for (var nodeIdx = 0; nodeIdx < manifest.Structure.Count; nodeIdx++)
        {
            var node = manifest.Structure[nodeIdx];
            if (node.Part is { } part)
            {
                TreePanel.Children.Add(BuildPartHeader(part, nodeIdx));
                if (!_collapsedIds.Contains(part.Id))
                {
                    foreach (var ch in part.Chapters)
                    {
                        chapterIndex++;
                        AddChapterBlock(ch, chapterIndex, indent: 10);
                    }
                }
            }
            else if (node.Chapter is { } ch)
            {
                chapterIndex++;
                AddChapterBlock(ch, chapterIndex, indent: 0);
            }
        }

        // 3. Back matter (Buchende)
        if (manifest.Back.Count > 0)
        {
            TreePanel.Children.Add(SectionHeading("Buchende"));
            foreach (var page in manifest.Back)
                TreePanel.Children.Add(BuildPageRow(page));
        }

        // 4. Unplaced scenes (Nicht zugeordnet)
        var unplaced = _session.Book.UnplacedSceneIds();
        if (unplaced.Count > 0)
        {
            TreePanel.Children.Add(SectionHeading("Nicht zugeordnet"));
            foreach (var sid in unplaced)
                TreePanel.Children.Add(BuildUnplacedRow(sid));
        }
    }

    private void AddChapterBlock(Chapter ch, int chapterNumber, double indent)
    {
        TreePanel.Children.Add(BuildChapterHeader(ch, chapterNumber, indent));
        if (_collapsedIds.Contains(ch.Id)) return;

        for (var i = 0; i < ch.SceneIds.Count; i++)
            TreePanel.Children.Add(BuildSceneRow(ch, ch.SceneIds[i], i, indent + 12));
    }

    private static TextBlock SectionHeading(string text) => new()
    {
        Text = text.ToUpperInvariant(),
        FontSize = 10.5,
        FontWeight = FontWeights.SemiBold,
        Opacity = 0.56,
        Margin = new Thickness(10, 12, 8, 3)
    };

    /// <summary>Windows 11 signature 3px vertical system-accent indicator pill.</summary>
    private static Border SelectionAccentPill(bool visible) => new()
    {
        Width = 3,
        Height = 16,
        CornerRadius = new CornerRadius(1.5),
        VerticalAlignment = VerticalAlignment.Center,
        Background = visible
            ? (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"]
            : new SolidColorBrush(Microsoft.UI.Colors.Transparent)
    };

    private UIElement BuildPartHeader(Part part, int nodeIdx)
    {
        var collapsed = _collapsedIds.Contains(part.Id);
        var grid = new Grid { ColumnSpacing = 4 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var chev = new Button
        {
            Padding = new Thickness(3),
            CornerRadius = new CornerRadius(4),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Content = new FontIcon { Glyph = collapsed ? "\uE76C" : "\uE70D", FontSize = 10, Opacity = 0.7 }
        };
        chev.Click += (_, _) =>
        {
            if (!_collapsedIds.Add(part.Id)) _collapsedIds.Remove(part.Id);
            Rebuild();
        };

        var titleBtn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(6, 5, 6, 5),
            CornerRadius = new CornerRadius(5),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Content = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(part.Title) ? "Ohne Titel" : part.Title,
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                Foreground = (Brush)Application.Current.Resources["ZadurWarmAmberBrush"],
                TextTrimming = TextTrimming.CharacterEllipsis
            }
        };
        titleBtn.Click += (_, _) => TargetSelected?.Invoke(new InspectorTarget(InspectorTargetKind.Part, part.Id));
        titleBtn.ContextRequested += (_, args) =>
        {
            args.Handled = true;
            ShowPartContextMenu(titleBtn, part);
        };

        Grid.SetColumn(titleBtn, 1);
        grid.Children.Add(chev);
        grid.Children.Add(titleBtn);
        grid.Margin = new Thickness(2, 8, 2, 2);
        return grid;
    }

    private UIElement BuildChapterHeader(Chapter ch, int number, double indent)
    {
        var collapsed = _collapsedIds.Contains(ch.Id);
        var words = ch.SceneIds.Sum(id => _session!.SceneWordCounts.GetValueOrDefault(id));

        var grid = new Grid { Margin = new Thickness(indent + 2, 4, 2, 1), ColumnSpacing = 4 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var chev = new Button
        {
            Padding = new Thickness(3),
            CornerRadius = new CornerRadius(4),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Content = new FontIcon { Glyph = collapsed ? "\uE76C" : "\uE70D", FontSize = 10, Opacity = 0.65 }
        };
        chev.Click += (_, _) =>
        {
            if (!_collapsedIds.Add(ch.Id)) _collapsedIds.Remove(ch.Id);
            Rebuild();
        };

        var label = string.IsNullOrWhiteSpace(ch.Title) ? $"Kapitel {number}" : ch.Title;
        var titleBtn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(4, 4, 4, 4),
            CornerRadius = new CornerRadius(5),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Content = new TextBlock
            {
                Text = label,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis
            }
        };
        titleBtn.Click += (_, _) => TargetSelected?.Invoke(new InspectorTarget(InspectorTargetKind.Chapter, ch.Id));
        titleBtn.ContextRequested += (_, args) =>
        {
            args.Handled = true;
            ShowChapterContextMenu(titleBtn, ch);
        };

        var countText = new TextBlock
        {
            Text = words > 0 ? words.ToString("N0") : "",
            FontSize = 11,
            Opacity = 0.52,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0)
        };

        Grid.SetColumn(titleBtn, 1);
        Grid.SetColumn(countText, 2);
        grid.Children.Add(chev);
        grid.Children.Add(titleBtn);
        grid.Children.Add(countText);
        return grid;
    }

    private UIElement BuildSceneRow(Chapter chapter, string sceneId, int sceneIndex, double indent)
    {
        var isSelected = _session!.SelectedSceneId == sceneId;
        var title = _session.SceneTitles.GetValueOrDefault(sceneId, sceneId);
        var words = _session.SceneWordCounts.GetValueOrDefault(sceneId);
        SceneFile? scene = null;
        try { scene = _session.Book.ReadScene(sceneId); } catch { }

        var statusBrushKey = scene?.Status switch
        {
            SceneStatus.Revised => "StatusRevisedBrush",
            SceneStatus.Done => "StatusFinalBrush",
            _ => "StatusDraftBrush"
        };

        var rowGrid = new Grid { ColumnSpacing = 7 };
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Windows 11 active accent pill
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Status dot
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var pill = SelectionAccentPill(isSelected);

        var dot = new Ellipse
        {
            Width = 6.5,
            Height = 6.5,
            Fill = (Brush)Application.Current.Resources[statusBrushKey],
            VerticalAlignment = VerticalAlignment.Center
        };

        var titleText = new TextBlock
        {
            Text = title,
            FontSize = 13,
            FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };

        var countText = new TextBlock
        {
            Text = words > 0 ? words.ToString("N0") : "",
            FontSize = 11,
            Opacity = isSelected ? 0.72 : 0.52,
            VerticalAlignment = VerticalAlignment.Center
        };

        Grid.SetColumn(dot, 1);
        Grid.SetColumn(titleText, 2);
        Grid.SetColumn(countText, 3);
        rowGrid.Children.Add(pill);
        rowGrid.Children.Add(dot);
        rowGrid.Children.Add(titleText);
        rowGrid.Children.Add(countText);

        var btn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(indent, 1, 2, 1),
            Padding = new Thickness(4, 6, 8, 6),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(0),
            Background = isSelected
                ? (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"]
                : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Content = rowGrid
        };

        if (scene is not null && scene.FactList.Count > 0)
        {
            var tip = string.Join("\n", scene.FactList.Select(f => $"{f.Key}: {f.Value}"));
            ToolTipService.SetToolTip(btn, tip);
        }

        btn.Click += async (_, _) =>
        {
            await _session.SelectSceneAsync(sceneId);
            TargetSelected?.Invoke(new InspectorTarget(InspectorTargetKind.Scene, sceneId));
            Rebuild();
        };
        btn.ContextRequested += (_, args) =>
        {
            args.Handled = true;
            ShowSceneContextMenu(btn, chapter, sceneId, sceneIndex);
        };
        return btn;
    }

    private UIElement BuildPageRow(BookPage page)
    {
        var isSelected = _session!.SelectedSceneId == page.SceneId;
        var title = _session.SceneTitles.GetValueOrDefault(page.SceneId, page.PageKind.Label());

        var rowGrid = new Grid { ColumnSpacing = 7 };
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var pill = SelectionAccentPill(isSelected);
        var ico = new FontIcon { Glyph = "\uE8A5", FontSize = 12, Opacity = 0.72, VerticalAlignment = VerticalAlignment.Center };
        var lbl = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(title) ? page.PageKind.Label() : title,
            FontSize = 13,
            FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(ico, 1);
        Grid.SetColumn(lbl, 2);
        rowGrid.Children.Add(pill);
        rowGrid.Children.Add(ico);
        rowGrid.Children.Add(lbl);

        var btn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(8, 1, 2, 1),
            Padding = new Thickness(4, 6, 8, 6),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(0),
            Background = isSelected
                ? (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"]
                : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Content = rowGrid
        };

        btn.Click += async (_, _) =>
        {
            await _session.SelectSceneAsync(page.SceneId);
            TargetSelected?.Invoke(new InspectorTarget(InspectorTargetKind.Scene, page.SceneId));
            Rebuild();
        };
        btn.ContextRequested += (_, args) =>
        {
            args.Handled = true;
            var flyout = new MenuFlyout();
            var del = new MenuFlyoutItem { Text = "Buchseite entfernen" };
            del.Click += async (_, _) =>
            {
                var ok = await WindowHelper.ConfirmAsync(XamlRoot, "Buchseite entfernen?", $"„{title}“ wird entfernt (im Verlauf bleibt sie erhalten).", "Entfernen");
                if (ok) await _session.DeleteSceneAsync(page.SceneId);
            };
            flyout.Items.Add(del);
            flyout.ShowAt(btn);
        };
        return btn;
    }

    private UIElement BuildUnplacedRow(string sceneId)
    {
        var isSelected = _session!.SelectedSceneId == sceneId;
        var title = _session.SceneTitles.GetValueOrDefault(sceneId, sceneId);

        var rowGrid = new Grid { ColumnSpacing = 7 };
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rowGrid.Children.Add(SelectionAccentPill(isSelected));
        var lbl = new TextBlock { Text = title, FontSize = 12.5, Opacity = 0.82, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(lbl, 1);
        rowGrid.Children.Add(lbl);

        var btn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(8, 1, 2, 1),
            Padding = new Thickness(4, 5, 8, 5),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(0),
            Background = isSelected
                ? (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"]
                : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Content = rowGrid
        };
        btn.Click += async (_, _) =>
        {
            await _session.SelectSceneAsync(sceneId);
            TargetSelected?.Invoke(new InspectorTarget(InspectorTargetKind.Scene, sceneId));
            Rebuild();
        };
        btn.ContextRequested += (_, args) =>
        {
            args.Handled = true;
            var flyout = new MenuFlyout();
            var place = new MenuFlyoutItem { Text = "Ins letzte Kapitel einordnen" };
            place.Click += (_, _) =>
            {
                _session.UpdateManifest(m =>
                {
                    var ch = m.Chapters.LastOrDefault();
                    if (ch is not null && !ch.SceneIds.Contains(sceneId))
                        ch.SceneIds.Add(sceneId);
                });
            };
            flyout.Items.Add(place);
            flyout.ShowAt(btn);
        };
        return btn;
    }

    private void ShowSceneContextMenu(FrameworkElement anchor, Chapter chapter, string sceneId, int index)
    {
        if (_session is null) return;
        var flyout = new MenuFlyout();

        var newAfter = new MenuFlyoutItem { Text = "Neue Szene danach" };
        newAfter.Click += async (_, _) => await _session.AddSceneAsync(chapter.Id, afterSceneId: sceneId);
        flyout.Items.Add(newAfter);

        var rename = new MenuFlyoutItem { Text = "Umbenennen …" };
        rename.Click += async (_, _) =>
        {
            var sc = _session.Book.ReadScene(sceneId);
            var name = await WindowHelper.PromptTextAsync(XamlRoot, "Szene umbenennen", "Titel der Szene:", sc.Title ?? "");
            if (name is null) return;
            sc.Title = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
            _session.Book.WriteScene(sc);
            if (_session.CurrentScene?.Id == sceneId) _session.CurrentScene.Title = sc.Title;
            _session.RefreshSceneIndex();
            Rebuild();
        };
        flyout.Items.Add(rename);

        flyout.Items.Add(new MenuFlyoutSeparator());

        if (index > 0)
        {
            var up = new MenuFlyoutItem { Text = "Nach oben verschieben" };
            up.Click += (_, _) =>
            {
                _session.UpdateManifest(m =>
                {
                    var ch = m.Chapters.FirstOrDefault(c => c.Id == chapter.Id);
                    if (ch is null || index <= 0 || index >= ch.SceneIds.Count) return;
                    (ch.SceneIds[index - 1], ch.SceneIds[index]) = (ch.SceneIds[index], ch.SceneIds[index - 1]);
                });
            };
            flyout.Items.Add(up);
        }

        if (index < chapter.SceneIds.Count - 1)
        {
            var down = new MenuFlyoutItem { Text = "Nach unten verschieben" };
            down.Click += (_, _) =>
            {
                _session.UpdateManifest(m =>
                {
                    var ch = m.Chapters.FirstOrDefault(c => c.Id == chapter.Id);
                    if (ch is null || index < 0 || index >= ch.SceneIds.Count - 1) return;
                    (ch.SceneIds[index + 1], ch.SceneIds[index]) = (ch.SceneIds[index], ch.SceneIds[index + 1]);
                });
            };
            flyout.Items.Add(down);
        }

        if (_session.Book.Manifest.Chapters.Count > 1)
        {
            var moveSub = new MenuFlyoutSubItem { Text = "In anderes Kapitel verschieben" };
            foreach (var targetCh in _session.Book.Manifest.Chapters.Where(c => c.Id != chapter.Id))
            {
                var targetId = targetCh.Id;
                var item = new MenuFlyoutItem { Text = string.IsNullOrWhiteSpace(targetCh.Title) ? "Ohne Titel" : targetCh.Title };
                item.Click += (_, _) =>
                {
                    _session.UpdateManifest(m =>
                    {
                        var src = m.Chapters.FirstOrDefault(c => c.Id == chapter.Id);
                        var dst = m.Chapters.FirstOrDefault(c => c.Id == targetId);
                        if (src is null || dst is null) return;
                        src.SceneIds.Remove(sceneId);
                        dst.SceneIds.Add(sceneId);
                    });
                };
                moveSub.Items.Add(item);
            }
            flyout.Items.Add(moveSub);
        }

        flyout.Items.Add(new MenuFlyoutSeparator());

        var del = new MenuFlyoutItem { Text = "Szene entfernen …" };
        del.Click += async (_, _) =>
        {
            var t = _session.SceneTitles.GetValueOrDefault(sceneId, sceneId);
            var ok = await WindowHelper.ConfirmAsync(XamlRoot, "Szene entfernen?", $"„{t}“ wird aus dem Buch entfernt. Im Verlauf bleibt sie erhalten.", "Entfernen");
            if (ok) await _session.DeleteSceneAsync(sceneId);
        };
        flyout.Items.Add(del);

        flyout.ShowAt(anchor);
    }

    private void ShowChapterContextMenu(FrameworkElement anchor, Chapter chapter)
    {
        if (_session is null) return;
        var flyout = new MenuFlyout();

        var addScene = new MenuFlyoutItem { Text = "Neue Szene in diesem Kapitel" };
        addScene.Click += async (_, _) => await _session.AddSceneAsync(chapter.Id);
        flyout.Items.Add(addScene);

        var rename = new MenuFlyoutItem { Text = "Kapitel umbenennen …" };
        rename.Click += async (_, _) =>
        {
            var name = await WindowHelper.PromptTextAsync(XamlRoot, "Kapitel umbenennen", "Titel des Kapitels:", chapter.Title);
            if (name is null) return;
            _session.UpdateManifest(m =>
            {
                var ch = m.Chapters.FirstOrDefault(c => c.Id == chapter.Id);
                if (ch is not null) ch.Title = name.Trim();
            });
        };
        flyout.Items.Add(rename);

        flyout.Items.Add(new MenuFlyoutSeparator());

        var del = new MenuFlyoutItem { Text = "Kapitel entfernen …" };
        del.IsEnabled = _session.Book.Manifest.Chapters.Count > 1;
        del.Click += async (_, _) =>
        {
            var ok = await WindowHelper.ConfirmAsync(XamlRoot, "Kapitel entfernen?", $"Kapitel „{chapter.Title}“ und seine {chapter.SceneIds.Count} Szene(n) aus dem Buch entfernen?", "Entfernen");
            if (!ok) return;
            await _session.PersistAsync();
            foreach (var sid in chapter.SceneIds.ToList())
                _session.Book.DeleteScene(sid);
            _session.UpdateManifest(m =>
            {
                m.Structure.RemoveAll(n => n.Chapter?.Id == chapter.Id);
                foreach (var n in m.Structure.Where(n => n.Part is not null))
                    n.Part!.Chapters.RemoveAll(c => c.Id == chapter.Id);
            });
            Rebuild();
        };
        flyout.Items.Add(del);

        flyout.ShowAt(anchor);
    }

    private void ShowPartContextMenu(FrameworkElement anchor, Part part)
    {
        if (_session is null) return;
        var flyout = new MenuFlyout();

        var rename = new MenuFlyoutItem { Text = "Teil umbenennen …" };
        rename.Click += async (_, _) =>
        {
            var name = await WindowHelper.PromptTextAsync(XamlRoot, "Teil umbenennen", "Titel des Teils:", part.Title);
            if (name is null) return;
            _session.UpdateManifest(m =>
            {
                var p = m.Structure.FirstOrDefault(n => n.Part?.Id == part.Id)?.Part;
                if (p is not null) p.Title = name.Trim();
            });
        };
        flyout.Items.Add(rename);

        var dissolve = new MenuFlyoutItem { Text = "Teil auflösen (Kapitel behalten)" };
        dissolve.Click += (_, _) =>
        {
            _session.UpdateManifest(m =>
            {
                var idx = m.Structure.FindIndex(n => n.Part?.Id == part.Id);
                if (idx < 0) return;
                var chapters = m.Structure[idx].Part!.Chapters;
                m.Structure.RemoveAt(idx);
                for (var i = 0; i < chapters.Count; i++)
                    m.Structure.Insert(idx + i, StructureNode.FromChapter(chapters[i]));
            });
        };
        flyout.Items.Add(dissolve);

        flyout.ShowAt(anchor);
    }

    public void PopulateAddMenu(MenuFlyout flyout)
    {
        flyout.Items.Clear();

        var newScene = new MenuFlyoutItem { Text = "Neue Szene", Icon = new FontIcon { Glyph = "\uE8A5" } };
        newScene.Click += async (_, _) => await AddSceneAsync();
        flyout.Items.Add(newScene);

        var newChapter = new MenuFlyoutItem { Text = "Neues Kapitel …", Icon = new FontIcon { Glyph = "\uE8F1" } };
        newChapter.Click += async (_, _) => await AddChapterPromptAsync();
        flyout.Items.Add(newChapter);

        var newPart = new MenuFlyoutItem { Text = "Neuer Teil …", Icon = new FontIcon { Glyph = "\uE82D" } };
        newPart.Click += async (_, _) => await AddPartPromptAsync();
        flyout.Items.Add(newPart);

        flyout.Items.Add(new MenuFlyoutSeparator());

        var pageSub = new MenuFlyoutSubItem { Text = "Buchseite hinzufügen", Icon = new FontIcon { Glyph = "\uE7C3" } };
        foreach (var kind in Enum.GetValues<PageKind>())
        {
            var k = kind;
            var item = new MenuFlyoutItem { Text = k.Label() };
            item.Click += async (_, _) =>
            {
                if (_session is not null) await _session.AddPageAsync(k);
            };
            pageSub.Items.Add(item);
        }
        flyout.Items.Add(pageSub);
    }

    public async Task AddSceneAsync()
    {
        if (_session is null) return;
        var ch = _session.Book.Manifest.Chapters.FirstOrDefault(c => _session.SelectedSceneId is not null && c.SceneIds.Contains(_session.SelectedSceneId))
                 ?? _session.Book.Manifest.Chapters.LastOrDefault();
        if (ch is not null)
            await _session.AddSceneAsync(ch.Id, _session.SelectedSceneId);
    }

    public async Task AddChapterPromptAsync()
    {
        if (_session is null || XamlRoot is null) return;
        var title = await WindowHelper.PromptTextAsync(XamlRoot, "Neues Kapitel", "Titel des neuen Kapitels:", $"Kapitel {_session.Book.Manifest.Chapters.Count + 1}", primaryText: "Anlegen");
        if (title is not null)
            await _session.AddChapterAsync(title.Trim());
    }

    public async Task AddPartPromptAsync()
    {
        if (_session is null || XamlRoot is null) return;
        var existingParts = _session.Book.Manifest.Structure.Count(n => n.Part is not null);
        var title = await WindowHelper.PromptTextAsync(XamlRoot, "Neuer Teil", "Titel des neuen Teils:", $"Teil {existingParts + 1}", primaryText: "Anlegen");
        if (title is null) return;
        var sceneId = _session.Book.Manifest.NewSceneId(_session.Book.UnplacedSceneIds());
        Directory.CreateDirectory(System.IO.Path.Combine(_session.Book.DirectoryPath, SceneFile.Folder));
        File.WriteAllBytes(_session.Book.GetScenePath(sceneId), []);
        var ch = new Chapter(_session.Book.Manifest.NewChapterId(), "Kapitel 1", [sceneId]);
        var part = new Part(ZadurId.Make("p", _session.Book.Manifest.AllIds()), title.Trim(), [ch]);
        _session.UpdateManifest(m => m.Structure.Add(StructureNode.FromPart(part)));
        Rebuild();
        TargetSelected?.Invoke(new InspectorTarget(InspectorTargetKind.Part, part.Id));
    }

    private void OnBookHeaderClick(object sender, RoutedEventArgs e) =>
        TargetSelected?.Invoke(new InspectorTarget(InspectorTargetKind.Book));
}
