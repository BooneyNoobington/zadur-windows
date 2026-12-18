using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Zadur.App.Services;
using Zadur.App.ViewModels;
using Zadur.Core.Crypto;
using Zadur.Core.Git;
using Zadur.Core.Model;

namespace Zadur.App.Views;

public sealed partial class InspectorPane : UserControl
{
    private BookSession? _session;
    private InspectorTarget _target = new(InspectorTargetKind.Scene);
    private int _activeTab;
    private string _notesFilter = "all"; // all | comments | todos | scene
    private string? _selectedFeedbackId;

    public int ActiveTabIndex => _activeTab;

    public event Action? CloseRequested;
    public event Action? OpenBackupsRequested;
    public event Action? OpenServerRequested;
    public event Action<string?>? ExportProofRequested;
    public event Action? NewFeedbackRequested;
    public event Action? ImportWordRequested;
    public event Action? OpenHistoryGraphRequested;
    public event Action<string>? OpenWikiEntryRequested;

    public InspectorPane()
    {
        InitializeComponent();
    }

    public void BindSession(BookSession? session)
    {
        _session = session;
        _target = new InspectorTarget(InspectorTargetKind.Scene, session?.SelectedSceneId);
        RefreshAll();
    }

    public void SetTarget(InspectorTarget target)
    {
        _target = target;
        SelectTab(0);
        RebuildDetails();
    }

    public void SelectTab(int index)
    {
        _activeTab = index;
        (HeaderIcon.Glyph, HeaderTitle.Text) = index switch
        {
            1 => ("\uE81C", "Szenen-Verlauf"),
            2 => ("\uE90A", "Notizen & TODOs"),
            3 => ("\uE8BD", "Feedback-Postfach"),
            _ => ("\uE946", _target.Kind switch
            {
                InspectorTargetKind.Book => "Buchdetails",
                InspectorTargetKind.Chapter => "Kapiteldetails",
                InspectorTargetKind.Part => "Teildetails",
                _ => "Szenendetails"
            })
        };

        DetailsScroll.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        HistoryScroll.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        NotesScroll.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;
        FeedbackScroll.Visibility = index == 3 ? Visibility.Visible : Visibility.Collapsed;
    }

    public void RefreshAll()
    {
        RebuildDetails();
        RebuildHistory();
        RebuildNotes();
        RebuildFeedback();
    }

    public void RebuildDetails()
    {
        DetailsPanel.Children.Clear();
        if (_session is null) return;

        // Scope switcher (Aktuelle Szene vs Buch-Metadaten)
        var scopeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var sceneBtn = new ToggleButton
        {
            Content = "Szene",
            IsChecked = _target.Kind == InspectorTargetKind.Scene,
            Padding = new Thickness(10, 4, 10, 4),
            FontSize = 12
        };
        sceneBtn.Click += (_, _) => { _target = new(InspectorTargetKind.Scene, _session.SelectedSceneId); RebuildDetails(); };

        var bookBtn = new ToggleButton
        {
            Content = "Buch",
            IsChecked = _target.Kind == InspectorTargetKind.Book,
            Padding = new Thickness(10, 4, 10, 4),
            FontSize = 12
        };
        bookBtn.Click += (_, _) => { _target = new(InspectorTargetKind.Book); RebuildDetails(); };

        scopeRow.Children.Add(sceneBtn);
        scopeRow.Children.Add(bookBtn);
        DetailsPanel.Children.Add(scopeRow);

        switch (_target.Kind)
        {
            case InspectorTargetKind.Book:
                BuildBookDetails();
                break;
            case InspectorTargetKind.Chapter:
                var ch = _session.Book.Manifest.Chapters.FirstOrDefault(c => c.Id == _target.Id);
                if (ch is not null) BuildChapterDetails(ch);
                else BuildSceneDetails();
                break;
            case InspectorTargetKind.Part:
                var part = _session.Book.Manifest.Structure.FirstOrDefault(n => n.Part?.Id == _target.Id)?.Part;
                if (part is not null) BuildPartDetails(part);
                else BuildSceneDetails();
                break;
            default:
                BuildSceneDetails();
                break;
        }
    }

    private void BuildSceneDetails()
    {
        var scene = _session?.CurrentScene;
        if (_session is null || scene is null)
        {
            DetailsPanel.Children.Add(Muted("Keine Szene ausgewählt."));
            return;
        }

        // Title
        var titleBox = new TextBox { Header = "Titel", Text = scene.Title ?? "", PlaceholderText = "Szenentitel" };
        titleBox.LostFocus += (_, _) =>
        {
            var val = string.IsNullOrWhiteSpace(titleBox.Text) ? null : titleBox.Text.Trim();
            if (val != scene.Title)
                _session.UpdateSceneMetadata(s => s.Title = val);
        };
        DetailsPanel.Children.Add(titleBox);

        // Status
        var statusCombo = new ComboBox { Header = "Status", HorizontalAlignment = HorizontalAlignment.Stretch };
        var statuses = Enum.GetValues<SceneStatus>();
        foreach (var st in statuses)
            statusCombo.Items.Add(st.Label());
        statusCombo.SelectedIndex = Array.IndexOf(statuses, scene.Status);
        statusCombo.SelectionChanged += (_, _) =>
        {
            if (statusCombo.SelectedIndex >= 0 && statuses[statusCombo.SelectedIndex] != scene.Status)
                _session.UpdateSceneMetadata(s => s.Status = statuses[statusCombo.SelectedIndex]);
        };
        DetailsPanel.Children.Add(statusCombo);

        // Summary (Synopsis)
        var summaryBox = new TextBox
        {
            Header = "Kurzfassung",
            Text = scene.Synopsis ?? "",
            PlaceholderText = "Worum geht es in dieser Szene?",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 68
        };
        summaryBox.LostFocus += (_, _) =>
        {
            var val = string.IsNullOrWhiteSpace(summaryBox.Text) ? null : summaryBox.Text.Trim();
            if (val != scene.Synopsis)
                _session.UpdateSceneMetadata(s => s.Synopsis = val);
        };
        DetailsPanel.Children.Add(summaryBox);

        // Facts (with inherited hints & [[Wiki]] links)
        var inherited = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var ch = _session.Book.Manifest.ChapterContaining(scene.Id);
        if (ch is not null)
        {
            var pt = _session.Book.Manifest.PartContainingChapter(ch.Id);
            if (pt is not null)
                foreach (var f in pt.Facts) inherited[f.Key] = f.Value;
            foreach (var f in ch.Facts) inherited[f.Key] = f.Value;
        }
        BuildFactsEditor(
            "Fakten (für Zeitleiste & Übersicht)",
            scene.FactList,
            inherited,
            updated => _session.UpdateSceneMetadata(s => s.FactList = updated));
    }

    private void BuildChapterDetails(Chapter chapter)
    {
        if (_session is null) return;
        var titleBox = new TextBox { Header = "Kapiteltitel", Text = chapter.Title };
        titleBox.LostFocus += (_, _) =>
        {
            var val = titleBox.Text.Trim();
            if (val != chapter.Title)
                _session.UpdateManifest(m =>
                {
                    var c = m.Chapters.FirstOrDefault(x => x.Id == chapter.Id);
                    if (c is not null) c.Title = val;
                });
        };
        DetailsPanel.Children.Add(titleBox);

        BuildFactsEditor(
            "Kapitel-Fakten (vererben sich an Szenen)",
            chapter.Facts,
            new Dictionary<string, string>(),
            updated => _session.UpdateManifest(m =>
            {
                var c = m.Chapters.FirstOrDefault(x => x.Id == chapter.Id);
                if (c is not null) c.Facts = updated;
            }));
    }

    private void BuildPartDetails(Part part)
    {
        if (_session is null) return;
        var titleBox = new TextBox { Header = "Teiltitel", Text = part.Title };
        titleBox.LostFocus += (_, _) =>
        {
            var val = titleBox.Text.Trim();
            if (val != part.Title)
                _session.UpdateManifest(m =>
                {
                    var p = m.Structure.FirstOrDefault(n => n.Part?.Id == part.Id)?.Part;
                    if (p is not null) p.Title = val;
                });
        };
        DetailsPanel.Children.Add(titleBox);

        BuildFactsEditor(
            "Teil-Fakten (vererben sich an Kapitel & Szenen)",
            part.Facts,
            new Dictionary<string, string>(),
            updated => _session.UpdateManifest(m =>
            {
                var p = m.Structure.FirstOrDefault(n => n.Part?.Id == part.Id)?.Part;
                if (p is not null) p.Facts = updated;
            }));
    }

    private void BuildFactsEditor(
        string heading,
        List<Fact> currentFacts,
        IReadOnlyDictionary<string, string> inherited,
        Action<List<Fact>> save)
    {
        DetailsPanel.Children.Add(new TextBlock { Text = heading, FontWeight = FontWeights.SemiBold, FontSize = 12.5, Margin = new Thickness(0, 6, 0, 0) });

        var standardKeys = new[] { "Datum", "Uhrzeit", "Ort", "Perspektive" };
        var allKeys = standardKeys.Concat(currentFacts.Select(f => f.Key)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        foreach (var key in allKeys)
        {
            var k = key;
            var existing = currentFacts.FirstOrDefault(f => string.Equals(f.Key, k, StringComparison.OrdinalIgnoreCase));
            inherited.TryGetValue(k, out var inheritedVal);

            var box = new TextBox
            {
                Header = k,
                Text = existing?.Value ?? "",
                PlaceholderText = !string.IsNullOrEmpty(inheritedVal) ? $"Geerbt: {inheritedVal}" : $"{k} …"
            };
            box.LostFocus += (_, _) =>
            {
                var copy = currentFacts.Select(f => new Fact(f.Key, f.Value)).ToList();
                var idx = copy.FindIndex(f => string.Equals(f.Key, k, StringComparison.OrdinalIgnoreCase));
                var v = box.Text.Trim();
                if (string.IsNullOrEmpty(v))
                {
                    if (idx >= 0) copy.RemoveAt(idx);
                }
                else if (idx >= 0)
                {
                    copy[idx] = new Fact(copy[idx].Key, v);
                }
                else
                {
                    copy.Add(new Fact(k, v));
                }
                save(copy);
            };
            DetailsPanel.Children.Add(box);

            // Clickable [[Wiki]] link chip if fact contains wiki reference
            var effective = existing?.Value ?? inheritedVal;
            if (!string.IsNullOrEmpty(effective) && effective.Contains("[["))
            {
                var linkedTitle = new Fact(k, effective).LinkedTitle;
                if (!string.IsNullOrEmpty(linkedTitle))
                {
                    var found = _session?.WikiEntries.FirstOrDefault(w =>
                        w.Names.Any(n => string.Equals(n, linkedTitle, StringComparison.OrdinalIgnoreCase)));
                    if (found is not null)
                    {
                        var foundId = found.Id;
                        var linkBtn = new HyperlinkButton
                        {
                            Content = $"→ {found.Title} im Wiki öffnen",
                            Padding = new Thickness(0),
                            FontSize = 11.5
                        };
                        linkBtn.Click += (_, _) => OpenWikiEntryRequested?.Invoke(foundId);
                        DetailsPanel.Children.Add(linkBtn);
                    }
                }
            }
        }

        var addFactBtn = new Button { Content = "+ Eigenes Faktum", FontSize = 12, Padding = new Thickness(10, 4, 10, 4) };
        addFactBtn.Click += async (_, _) =>
        {
            var newKey = await WindowHelper.PromptTextAsync(XamlRoot, "Neues Faktum", "Name des Felds (z. B. Wetter, Figuren):", "", "z. B. Wetter", "Hinzufügen");
            if (string.IsNullOrWhiteSpace(newKey)) return;
            var copy = currentFacts.Select(f => new Fact(f.Key, f.Value)).ToList();
            if (!copy.Any(f => string.Equals(f.Key, newKey.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                copy.Add(new Fact(newKey.Trim(), "–"));
                save(copy);
                RebuildDetails();
            }
        };
        DetailsPanel.Children.Add(addFactBtn);
    }

    private void BuildBookDetails()
    {
        if (_session is null) return;
        var m = _session.Book.Manifest;

        var titleBox = new TextBox { Header = "Buchtitel", Text = m.Title };
        titleBox.LostFocus += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(titleBox.Text) && titleBox.Text.Trim() != m.Title)
                _session.UpdateManifest(man => man.Title = titleBox.Text.Trim());
        };
        DetailsPanel.Children.Add(titleBox);

        var authorsBox = new TextBox
        {
            Header = "Autor:innen (mit Komma trennen)",
            Text = string.Join(", ", m.Authors)
        };
        authorsBox.LostFocus += (_, _) =>
        {
            var list = authorsBox.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            if (!list.SequenceEqual(m.Authors))
                _session.UpdateManifest(man => man.Authors = list);
        };
        DetailsPanel.Children.Add(authorsBox);

        // Language
        var langBox = new TextBox { Header = "Sprache (z. B. de, de-AT, en)", Text = m.Language };
        langBox.LostFocus += (_, _) =>
        {
            var l = langBox.Text.Trim();
            if (!string.IsNullOrEmpty(l) && l != m.Language)
            {
                _session.UpdateManifest(man => man.Language = l);
                _session.RefreshSpellingVocabulary();
                if (_session.Editor is { IsReady: true })
                    _ = _session.Editor.ApplySettingsAsync(AppViewModel.Shared.Settings, _session.Book.Manifest);
            }
        };
        DetailsPanel.Children.Add(langBox);

        // Quote style
        var quoteCombo = new ComboBox { Header = "Anführungszeichen", HorizontalAlignment = HorizontalAlignment.Stretch };
        var styles = Enum.GetValues<QuoteStyle>();
        foreach (var qs in styles) quoteCombo.Items.Add(qs.Label());
        quoteCombo.SelectedIndex = Array.IndexOf(styles, m.EffectiveQuoteStyle);
        quoteCombo.SelectionChanged += async (_, _) =>
        {
            if (quoteCombo.SelectedIndex < 0) return;
            var chosen = styles[quoteCombo.SelectedIndex];
            if (chosen == m.EffectiveQuoteStyle) return;
            _session.UpdateManifest(man => man.Quotes = chosen);
            if (_session.Editor is { IsReady: true })
                await _session.Editor.ApplySettingsAsync(AppViewModel.Shared.Settings, _session.Book.Manifest);
        };
        DetailsPanel.Children.Add(quoteCombo);

        var alignQuotesBtn = new Button { Content = "Anführungszeichen im Buch angleichen …", HorizontalAlignment = HorizontalAlignment.Stretch };
        alignQuotesBtn.Click += async (_, _) =>
        {
            var style = _session.Book.Manifest.EffectiveQuoteStyle;
            var texts = _session.Book.Manifest.TextIds.Select(id =>
            {
                try { return _session.Book.ReadScene(id).Body; } catch { return ""; }
            }).ToList();
            var conv = QuoteConversion.TryCreate(style, texts);
            if (conv is null)
            {
                await WindowHelper.ShowMessageAsync(XamlRoot, "Anführungszeichen", QuoteConversion.NothingToDo(style));
                return;
            }
            if (await WindowHelper.ConfirmAsync(XamlRoot, conv.Question, conv.Explanation, "Angleichen", conv.Declining))
                await _session.ConvertAllQuotesAsync(conv.Style);
        };
        DetailsPanel.Children.Add(alignQuotesBtn);

        // Word Goal & Year
        var goalBox = new NumberBox
        {
            Header = "Wortziel des Buchs",
            Value = m.Goal ?? double.NaN,
            Minimum = 0,
            PlaceholderText = "z. B. 80000"
        };
        goalBox.LostFocus += (_, _) =>
        {
            int? g = double.IsNaN(goalBox.Value) || goalBox.Value <= 0 ? null : (int)goalBox.Value;
            if (g != m.Goal) _session.UpdateManifest(man => man.Goal = g);
        };
        DetailsPanel.Children.Add(goalBox);

        // License & Rights
        var licenseCombo = new ComboBox { Header = "Lizenz", HorizontalAlignment = HorizontalAlignment.Stretch };
        var presets = BookLicense.KnownLicenses;
        licenseCombo.Items.Add("Alle Rechte vorbehalten");
        foreach (var p in presets) licenseCombo.Items.Add($"{p.ShortName} – {p.German}");
        var currentLicIdx = string.IsNullOrWhiteSpace(m.License) ? 0 : presets.ToList().FindIndex(p => p.Id == m.License) + 1;
        licenseCombo.SelectedIndex = Math.Max(0, currentLicIdx);
        licenseCombo.SelectionChanged += (_, _) =>
        {
            string? newLic = licenseCombo.SelectedIndex <= 0 ? null : presets[licenseCombo.SelectedIndex - 1].Id;
            if (newLic != m.License)
                _session.UpdateManifest(man => man.License = newLic);
        };
        DetailsPanel.Children.Add(licenseCombo);

        var rightsBox = new TextBox
        {
            Header = "Rechtevermerk (optional)",
            Text = m.Rights ?? "",
            PlaceholderText = BookLicense.Statement(m.License, m.Language)
        };
        rightsBox.LostFocus += (_, _) =>
        {
            var r = string.IsNullOrWhiteSpace(rightsBox.Text) ? null : rightsBox.Text.Trim();
            if (r != m.Rights) _session.UpdateManifest(man => man.Rights = r);
        };
        DetailsPanel.Children.Add(rightsBox);

        // Cover section
        DetailsPanel.Children.Add(new TextBlock { Text = "Titelbild", FontWeight = FontWeights.SemiBold, FontSize = 12.5, Margin = new Thickness(0, 6, 0, 0) });
        var coverPath = CoverFile.CoverPath(_session.Book.DirectoryPath, m);
        var coverHost = new Border
        {
            Height = 140,
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
            AllowDrop = true
        };
        coverHost.DragOver += (_, e) =>
        {
            if (e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                e.AcceptedOperation = DataPackageOperation.Copy;
                e.DragUIOverride.Caption = "Als Titelbild festlegen";
            }
        };
        coverHost.Drop += async (_, e) =>
        {
            if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            var items = await e.DataView.GetStorageItemsAsync();
            if (items.FirstOrDefault() is StorageFile file && WindowHelper.IsSupportedCoverFile(file.Path))
            {
                try
                {
                    _session.Book.SetCover(file.Path);
                    AppViewModel.Shared.RefreshShelf();
                    RebuildDetails();
                }
                catch (Exception ex) { _session.RaiseError(ex.Message); }
            }
        };

        if (coverPath is not null && File.Exists(coverPath))
        {
            var img = new Image { Stretch = Stretch.Uniform };
            _ = LoadImageIntoAsync(img, coverPath);
            coverHost.Child = img;
        }
        else
        {
            coverHost.Child = new TextBlock
            {
                Text = "Bild hierher ziehen oder unten wählen",
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Opacity = 0.65,
                FontSize = 12
            };
        }
        DetailsPanel.Children.Add(coverHost);

        var coverBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var chooseCover = new Button { Content = "Bild wählen …" };
        chooseCover.Click += async (_, _) =>
        {
            if (App.MainWindowInstance is null) return;
            var path = await WindowHelper.PickOpenFileAsync(App.MainWindowInstance, [".jpg", ".jpeg", ".png", ".webp", ".bmp"]);
            if (path is null) return;
            try
            {
                _session.Book.SetCover(path);
                AppViewModel.Shared.RefreshShelf();
                RebuildDetails();
            }
            catch (Exception ex) { _session.RaiseError(ex.Message); }
        };
        coverBtns.Children.Add(chooseCover);

        if (coverPath is not null)
        {
            var remCover = new Button { Content = "Entfernen" };
            remCover.Click += (_, _) =>
            {
                _session.Book.RemoveCover();
                AppViewModel.Shared.RefreshShelf();
                RebuildDetails();
            };
            coverBtns.Children.Add(remCover);
        }
        DetailsPanel.Children.Add(coverBtns);

        // Quick Book Actions (Backups, Server, Proof)
        DetailsPanel.Children.Add(new TextBlock { Text = "Sicherheit & Abgleich", FontWeight = FontWeights.SemiBold, FontSize = 12.5, Margin = new Thickness(0, 8, 0, 0) });

        var backupBtn = new Button { Content = "Backups verwalten …", HorizontalAlignment = HorizontalAlignment.Stretch };
        backupBtn.Click += (_, _) => OpenBackupsRequested?.Invoke();
        DetailsPanel.Children.Add(backupBtn);

        var serverBtn = new Button
        {
            Content = _session.RemoteUrl is null ? "Server einrichten …" : "Server-Einstellungen …",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        serverBtn.Click += (_, _) => OpenServerRequested?.Invoke();
        DetailsPanel.Children.Add(serverBtn);

        var proofBtn = new Button { Content = "Nachweis exportieren …", HorizontalAlignment = HorizontalAlignment.Stretch };
        proofBtn.Click += (_, _) => ExportProofRequested?.Invoke(null);
        DetailsPanel.Children.Add(proofBtn);
    }

    // -------------------------------------------------------------------------
    // Tab 1: Verlauf (Scene History)

    public void RebuildHistory()
    {
        HistoryPanel.Children.Clear();
        if (_session is null) return;

        var topBar = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        topBar.Children.Add(new TextBlock
        {
            Text = "Szenen-Verlauf",
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        var graphBtn = new HyperlinkButton { Content = "Grafischer Verlauf", Padding = new Thickness(4, 2, 4, 2), FontSize = 12 };
        graphBtn.Click += (_, _) => OpenHistoryGraphRequested?.Invoke();
        Grid.SetColumn(graphBtn, 1);
        topBar.Children.Add(graphBtn);
        HistoryPanel.Children.Add(topBar);

        if (_session.SceneHistory.Count == 0)
        {
            HistoryPanel.Children.Add(Muted("Für diese Szene gibt es noch keinen Verlauf. Mit Strg+S sicherst du die erste Version."));
            return;
        }

        var milestonesByCommit = _session.Milestones.ToDictionary(m => m.Commit, m => m.Name, StringComparer.Ordinal);

        foreach (var ver in _session.SceneHistory)
        {
            var v = ver;
            var card = new Border
            {
                Padding = new Thickness(10, 8, 10, 8),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"]
            };

            var stack = new StackPanel { Spacing = 3 };

            // Row 1: Date + Snapshot/Milestone badges
            var metaRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            metaRow.Children.Add(new TextBlock
            {
                Text = v.Commit.Date.ToLocalTime().ToString("dd.MM.yy HH:mm"),
                FontSize = 11.5,
                Opacity = 0.7
            });
            if (v.IsSnapshot)
                metaRow.Children.Add(Badge("Schnappschuss", "#6B7280"));
            if (milestonesByCommit.TryGetValue(v.Commit.Hash, out var msName))
                metaRow.Children.Add(Badge(msName, "#9A5B2A"));
            stack.Children.Add(metaRow);

            // Row 2: Subject
            stack.Children.Add(new TextBlock
            {
                Text = v.Commit.Subject,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap
            });

            // Row 3: Note if present
            if (!string.IsNullOrWhiteSpace(v.Commit.Note))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = v.Commit.Note,
                    FontSize = 12,
                    FontStyle = Windows.UI.Text.FontStyle.Italic,
                    Opacity = 0.85,
                    TextWrapping = TextWrapping.Wrap
                });
            }

            // Row 4: Signature + Timestamp seals
            var seals = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            if (!v.IsSnapshot && _session.HistorySignatures.TryGetValue(v.Commit.Hash, out var sig) && sig.State != SignatureState.Unsigned)
            {
                var sigText = sig.State switch
                {
                    SignatureState.Good => $"✓ Signiert{(string.IsNullOrEmpty(sig.Signer) ? "" : $" ({sig.Signer})")}",
                    SignatureState.UnknownKey => "Signiert (Schlüssel unbekannt)",
                    SignatureState.Expired => "Signiert (Zertifikat abgelaufen)",
                    _ => "Signatur ungültig"
                };
                seals.Children.Add(new TextBlock
                {
                    Text = sigText,
                    FontSize = 11,
                    Foreground = sig.State == SignatureState.Good
                        ? new SolidColorBrush(Windows.UI.Color.FromArgb(255, 21, 128, 61))
                        : new SolidColorBrush(Windows.UI.Color.FromArgb(255, 180, 83, 9))
                });
            }
            if (!v.IsSnapshot && _session.AllStamps.TryGetValue(v.Commit.Hash, out var stamps) && stamps.Count > 0)
            {
                seals.Children.Add(new TextBlock
                {
                    Text = $"⏱ {stamps.Count} Zeitstempel",
                    FontSize = 11,
                    Opacity = 0.75
                });
            }
            if (seals.Children.Count > 0)
                stack.Children.Add(seals);

            card.Child = stack;
            var btn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(0),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                Content = card
            };
            btn.Click += async (_, _) => await _session.OpenComparisonAsync(v);
            btn.ContextRequested += (_, args) =>
            {
                args.Handled = true;
                ShowHistoryContextMenu(btn, v);
            };
            HistoryPanel.Children.Add(btn);
        }
    }

    private void ShowHistoryContextMenu(FrameworkElement anchor, SceneVersion version)
    {
        if (_session is null) return;
        var flyout = new MenuFlyout();

        var cmp = new MenuFlyoutItem { Text = "Mit aktuellem Text vergleichen" };
        cmp.Click += async (_, _) => await _session.OpenComparisonAsync(version);
        flyout.Items.Add(cmp);

        if (!version.IsSnapshot)
        {
            var note = new MenuFlyoutItem { Text = string.IsNullOrEmpty(version.Commit.Note) ? "Notiz hinzufügen …" : "Notiz bearbeiten …" };
            note.Click += async (_, _) =>
            {
                var txt = await WindowHelper.PromptTextAsync(XamlRoot, "Notiz zur Version", "Notiz:", version.Commit.Note ?? "");
                if (txt is not null) await _session.AddNoteToVersionAsync(version.Commit.Hash, txt);
            };
            flyout.Items.Add(note);

            var stamp = new MenuFlyoutItem { Text = "Zeitstempel jetzt holen" };
            stamp.Click += async (_, _) =>
            {
                await _session.Book.Stamps.QueueVersionAsync(version.Commit.Hash, daily: false);
                await _session.ProcessStampsAsync(silent: false);
            };
            flyout.Items.Add(stamp);

            var proof = new MenuFlyoutItem { Text = "Nachweis für diese Version exportieren …" };
            proof.Click += (_, _) => ExportProofRequested?.Invoke(version.Commit.Hash);
            flyout.Items.Add(proof);
        }

        flyout.ShowAt(anchor);
    }

    // -------------------------------------------------------------------------
    // Tab 2: Notizen (Comments & TODOs across whole book)

    public void RebuildNotes()
    {
        NotesPanel.Children.Clear();
        if (_session is null) return;

        // Reader / own-book banner
        if (_session.ReaderName is not null)
        {
            var banner = new Border
            {
                Padding = new Thickness(10, 8, 10, 8),
                CornerRadius = new CornerRadius(6),
                Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
                BorderThickness = new Thickness(1),
                BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"]
            };
            var bStack = new StackPanel { Spacing = 6 };
            bStack.Children.Add(new TextBlock
            {
                Text = _session.IsOwnBookMarked
                    ? "Als dein eigenes Buch markiert (Kommentare ohne @Name)."
                    : $"Du kommentierst als @{_session.ReaderName}. Schreibst du unter Pseudonym?",
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap
            });
            var toggleOwn = new HyperlinkButton
            {
                Content = _session.IsOwnBookMarked ? "Wieder als Leser kommentieren" : "Ja, es ist mein Buch",
                Padding = new Thickness(0),
                FontSize = 12
            };
            toggleOwn.Click += async (_, _) => await _session.ToggleOwnBookMarkAsync(!_session.IsOwnBookMarked);
            bStack.Children.Add(toggleOwn);
            banner.Child = bStack;
            NotesPanel.Children.Add(banner);
        }

        // Filter row
        var filterRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        foreach (var (key, label) in new[] { ("all", "Alle"), ("comments", "Komm."), ("todos", "TODOs"), ("scene", "Szene") })
        {
            var k = key;
            var tb = new ToggleButton
            {
                Content = label,
                IsChecked = _notesFilter == k,
                Padding = new Thickness(8, 3, 8, 3),
                FontSize = 11.5
            };
            tb.Click += (_, _) => { _notesFilter = k; RebuildNotes(); };
            filterRow.Children.Add(tb);
        }
        NotesPanel.Children.Add(filterRow);

        var filtered = _session.BookNotes.Where(n => _notesFilter switch
        {
            "comments" => n.Kind == NoteKind.Comment,
            "todos" => n.Kind == NoteKind.Todo,
            "scene" => n.SceneId == _session.SelectedSceneId,
            _ => true
        }).ToList();

        if (filtered.Count == 0)
        {
            NotesPanel.Children.Add(Muted("Keine Notizen in dieser Ansicht. Mit Strg+Alt+M fügst du einen Kommentar ein, mit Strg+Alt+T ein TODO."));
            return;
        }

        foreach (var note in filtered)
        {
            var n = note;
            var card = new Border
            {
                Padding = new Thickness(10, 8, 10, 8),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"]
            };

            var stack = new StackPanel { Spacing = 4 };
            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var title = new TextBlock
            {
                Text = (n.Kind == NoteKind.Todo ? "TODO · " : (n.Author is not null ? $"@{n.Author} · " : "")) + n.SceneTitle,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Opacity = 0.78,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            var doneBtn = new Button
            {
                Content = "Erledigt",
                FontSize = 11,
                Padding = new Thickness(7, 2, 7, 2)
            };
            doneBtn.Click += async (_, _) => await ResolveNoteAsync(n);
            Grid.SetColumn(doneBtn, 1);
            head.Children.Add(title);
            head.Children.Add(doneBtn);
            stack.Children.Add(head);

            if (!string.IsNullOrWhiteSpace(n.Highlighted))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = $"„{n.Highlighted}“",
                    FontSize = 12,
                    FontStyle = Windows.UI.Text.FontStyle.Italic,
                    Opacity = 0.72,
                    TextWrapping = TextWrapping.Wrap,
                    MaxLines = 2
                });
            }

            stack.Children.Add(new TextBlock
            {
                Text = n.Text,
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap
            });

            var jumpBtn = new HyperlinkButton
            {
                Content = "Zur Stelle springen",
                Padding = new Thickness(0),
                FontSize = 11.5
            };
            jumpBtn.Click += async (_, _) =>
            {
                if (_session.SelectedSceneId != n.SceneId)
                    await _session.SelectSceneAsync(n.SceneId);
                if (_session.Editor is { IsReady: true })
                    await _session.Editor.SelectAsync(n.From, n.To);
            };
            stack.Children.Add(jumpBtn);

            card.Child = stack;
            NotesPanel.Children.Add(card);
        }
    }

    private async Task ResolveNoteAsync(NoteItem note)
    {
        if (_session is null) return;
        if (_session.SelectedSceneId == note.SceneId && _session.Editor is { IsReady: true })
        {
            var text = await _session.Editor.GetTextAsync();
            var updated = CriticMarkup.Removing(note, text);
            if (updated is not null)
            {
                await _session.Editor.ReplaceTextAsync(updated);
                await _session.PersistAsync();
            }
        }
        else
        {
            var sc = _session.Book.ReadScene(note.SceneId);
            var updated = CriticMarkup.Removing(note, sc.Body);
            if (updated is not null)
            {
                sc.Body = updated;
                _session.Book.WriteScene(sc);
                _session.RefreshNotes();
            }
        }
    }

    // -------------------------------------------------------------------------
    // Tab 3: Feedback Inbox

    public void RebuildFeedback()
    {
        FeedbackPanel.Children.Clear();
        if (_session is null) return;

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var addBtn = new Button { Content = "+ Rückmeldung", FontSize = 12, Padding = new Thickness(10, 4, 10, 4) };
        addBtn.Click += (_, _) => NewFeedbackRequested?.Invoke();
        var wordBtn = new Button { Content = "Word (.docx) …", FontSize = 12, Padding = new Thickness(10, 4, 10, 4) };
        wordBtn.Click += (_, _) => ImportWordRequested?.Invoke();
        actions.Children.Add(addBtn);
        actions.Children.Add(wordBtn);
        FeedbackPanel.Children.Add(actions);

        if (_session.FeedbackEntries.Count == 0)
        {
            FeedbackPanel.Children.Add(Muted("Noch kein Feedback im Postfach. Hier kannst du Rückmeldungen von Testleser:innen sammeln oder Word-Kommentare aus einer .docx-Datei importieren."));
            return;
        }

        foreach (var entry in _session.FeedbackEntries)
        {
            var fb = entry;
            var expanded = _selectedFeedbackId == fb.Id;
            var card = new Border
            {
                Padding = new Thickness(10, 8, 10, 8),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"]
            };

            var stack = new StackPanel { Spacing = 5 };
            var headBtn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(0),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                Content = new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = string.IsNullOrWhiteSpace(fb.From) ? "Rückmeldung" : fb.From,
                            FontSize = 13,
                            FontWeight = FontWeights.SemiBold,
                            TextWrapping = TextWrapping.Wrap
                        },
                        new TextBlock
                        {
                            Text = $"{fb.Received:dd.MM.yyyy} · {(fb.IsDone ? "Erledigt" : "Offen")}" +
                                   (fb.WordComments.Count > 0 ? $" · {fb.OpenComments}/{fb.WordComments.Count} Word-Komm." : "") +
                                   (fb.Attachments.Count > 0 ? $" · {fb.Attachments.Count} Anhang" : ""),
                            FontSize = 11.5,
                            Opacity = 0.68
                        }
                    }
                }
            };
            headBtn.Click += (_, _) =>
            {
                _selectedFeedbackId = expanded ? null : fb.Id;
                RebuildFeedback();
            };
            stack.Children.Add(headBtn);

            if (expanded)
            {
                if (!string.IsNullOrWhiteSpace(fb.RefersTo))
                {
                    stack.Children.Add(new TextBlock
                    {
                        Text = $"Bezug: {fb.RefersTo}",
                        FontSize = 11.5,
                        Opacity = 0.72
                    });
                }

                if (!string.IsNullOrWhiteSpace(fb.Text))
                {
                    stack.Children.Add(new TextBlock
                    {
                        Text = fb.Text,
                        FontSize = 12.5,
                        TextWrapping = TextWrapping.Wrap,
                        IsTextSelectionEnabled = true
                    });
                }

                foreach (var att in fb.Attachments)
                {
                    var attPath = _session.Book.Feedback.AttachmentPath(att);
                    var display = FeedbackFolder.DisplayNameOfAttachment(att, fb);
                    var link = new HyperlinkButton { Content = $"📎 {display}", Padding = new Thickness(0), FontSize = 12 };
                    if (attPath is not null)
                        link.Click += (_, _) => WindowHelper.OpenWithDefaultApp(attPath);
                    stack.Children.Add(link);
                }

                if (fb.WordComments.Count > 0)
                {
                    stack.Children.Add(new TextBlock { Text = "Word-Kommentare", FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 0) });
                    var surroundings = _session.Book.Feedback.SurroundingsOf(fb);
                    for (var wi = 0; wi < fb.WordComments.Count; wi++)
                    {
                        var wcIdx = wi;
                        var wc = fb.WordComments[wi];
                        var wcBox = new Border
                        {
                            Padding = new Thickness(8, 6, 8, 6),
                            CornerRadius = new CornerRadius(4),
                            Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"]
                        };
                        var wcStack = new StackPanel { Spacing = 3 };
                        wcStack.Children.Add(new TextBlock
                        {
                            Text = $"{(wc.Placed ? "✓ " : "")}@{wc.Author}: {wc.Text}",
                            FontSize = 12,
                            TextWrapping = TextWrapping.Wrap,
                            Opacity = wc.Placed ? 0.6 : 1.0
                        });
                        if (!string.IsNullOrWhiteSpace(wc.Anchor))
                        {
                            wcStack.Children.Add(new TextBlock
                            {
                                Text = $"Stelle: „{wc.Anchor}“",
                                FontSize = 11,
                                FontStyle = Windows.UI.Text.FontStyle.Italic,
                                Opacity = 0.7,
                                TextWrapping = TextWrapping.Wrap
                            });
                        }
                        if (!wc.Placed)
                        {
                            var placeBtn = new HyperlinkButton { Content = "Im Manuskript platzieren", Padding = new Thickness(0), FontSize = 11.5 };
                            placeBtn.Click += async (_, _) => await PlaceWordCommentAsync(fb, wcIdx, wc, surroundings.GetValueOrDefault(wcIdx));
                            wcStack.Children.Add(placeBtn);
                        }
                        wcBox.Child = wcStack;
                        stack.Children.Add(wcBox);
                    }
                }

                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
                var toggleDone = new Button
                {
                    Content = fb.IsDone ? "Wieder öffnen" : "Als erledigt markieren",
                    FontSize = 11.5,
                    Padding = new Thickness(8, 3, 8, 3)
                };
                toggleDone.Click += (_, _) =>
                {
                    fb.IsDone = !fb.IsDone;
                    _session.Book.Feedback.Save(fb);
                    _session.RefreshFeedback();
                    RebuildFeedback();
                };

                var delBtn = new Button { Content = "Löschen", FontSize = 11.5, Padding = new Thickness(8, 3, 8, 3) };
                delBtn.Click += async (_, _) =>
                {
                    if (await WindowHelper.ConfirmAsync(XamlRoot, "Feedback löschen?", $"Rückmeldung von „{fb.From}“ wirklich entfernen?", "Löschen"))
                    {
                        _session.Book.Feedback.Delete(fb);
                        _session.RefreshFeedback();
                        _selectedFeedbackId = null;
                        RebuildFeedback();
                    }
                };

                row.Children.Add(toggleDone);
                row.Children.Add(delBtn);
                stack.Children.Add(row);
            }

            card.Child = stack;
            FeedbackPanel.Children.Add(card);
        }
    }

    private async Task PlaceWordCommentAsync(FeedbackEntry fb, int index, WordComment wc, SurroundingContext? context)
    {
        if (_session is null) return;
        var scenes = _session.Book.Manifest.TextIds.Select(id =>
        {
            try { return (id, _session.Book.ReadScene(id).Body); }
            catch { return (id, ""); }
        }).ToList();

        var found = new PassageFinder(scenes).Find(wc.Anchor, context);
        var formatted = string.IsNullOrWhiteSpace(wc.Author) ? wc.Text : $"@{wc.Author}: {wc.Text}";

        if (found is { } hit)
        {
            await _session.SelectSceneAsync(hit.SceneId);
            if (_session.Editor is Controls.EditorWebView ew && ew.IsReady)
            {
                await ew.CommentRangeAsync(hit.Range.Start, hit.Range.End, formatted);
                await _session.PersistAsync();
                _session.Book.Feedback.MarkPlaced([index], fb);
                _session.RefreshFeedback();
                RebuildFeedback();
                _session.ShowToast("Word-Kommentar im Manuskript platziert.");
            }
        }
        else
        {
            var insertHere = await WindowHelper.ConfirmAsync(
                XamlRoot,
                "Textstelle nicht automatisch gefunden",
                $"Die Stelle „{wc.Anchor}“ konnte im aktuellen Manuskript nicht eindeutig zugeordnet werden. Möchtest du den Kommentar an der aktuellen Schreibmarke einfügen?",
                "An Schreibmarke einfügen");
            if (insertHere && _session.Editor is { IsReady: true })
            {
                await _session.Editor.InsertCommentAsync(formatted);
                await _session.PersistAsync();
                _session.Book.Feedback.MarkPlaced([index], fb);
                _session.RefreshFeedback();
                RebuildFeedback();
            }
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();

    private static TextBlock Muted(string text) => new()
    {
        Text = text,
        FontSize = 12.5,
        Opacity = 0.65,
        TextWrapping = TextWrapping.Wrap
    };

    private static Border Badge(string text, string hexColor)
    {
        var c = Windows.UI.Color.FromArgb(
            255,
            Convert.ToByte(hexColor.Substring(1, 2), 16),
            Convert.ToByte(hexColor.Substring(3, 2), 16),
            Convert.ToByte(hexColor.Substring(5, 2), 16));
        return new Border
        {
            Padding = new Thickness(6, 1, 6, 1),
            CornerRadius = new CornerRadius(4),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(35, c.R, c.G, c.B)),
            Child = new TextBlock { Text = text, FontSize = 10.5, Foreground = new SolidColorBrush(c), FontWeight = FontWeights.SemiBold }
        };
    }

    private static async Task LoadImageIntoAsync(Image image, string path)
    {
        try
        {
            var bytes = await File.ReadAllBytesAsync(path);
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            await bmp.SetSourceAsync(ms.AsRandomAccessStream());
            image.Source = bmp;
        }
        catch { /* ignore */ }
    }
}
