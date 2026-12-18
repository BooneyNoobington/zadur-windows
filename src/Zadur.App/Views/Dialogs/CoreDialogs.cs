using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Zadur.App.Services;
using Zadur.App.ViewModels;
using Zadur.Core.Books;
using Zadur.Core.Model;

namespace Zadur.App.Views.Dialogs;

public sealed class NewBookDialog : ContentDialog
{
    private readonly Window _owner;
    private readonly TextBox _titleBox;
    private readonly TextBox _authorBox;
    private readonly ComboBox _langCombo;
    private readonly TextBox _folderBox;

    public string BookTitle => string.IsNullOrWhiteSpace(_titleBox.Text) ? "Neues Buch" : _titleBox.Text.Trim();
    public string AuthorName => _authorBox.Text.Trim();
    public string BookLanguage => _langCombo.SelectedIndex switch { 1 => "de-AT", 2 => "de-CH", 3 => "en", _ => "de" };
    public string DestinationDir => Path.Combine(_folderBox.Text.Trim(), $"{WindowHelper.SanitizeFileName(BookTitle)}{Book.FileExtension}");

    public NewBookDialog(Window owner, string defaultFolder)
    {
        _owner = owner;
        Title = "Neues Buch anlegen";
        PrimaryButtonText = "Buch anlegen";
        CloseButtonText = "Abbrechen";
        DefaultButton = ContentDialogButton.Primary;

        _titleBox = new TextBox { Header = "Titel", PlaceholderText = "z. B. Der Leuchtturm", MinWidth = 380 };
        _authorBox = new TextBox { Header = "Autor:in", Text = Environment.UserName, PlaceholderText = "Dein Name" };

        _langCombo = new ComboBox { Header = "Sprache", HorizontalAlignment = HorizontalAlignment.Stretch };
        _langCombo.Items.Add("Deutsch (Deutschland) – de");
        _langCombo.Items.Add("Deutsch (Österreich) – de-AT");
        _langCombo.Items.Add("Deutsch (Schweiz) – de-CH");
        _langCombo.Items.Add("English – en");
        _langCombo.SelectedIndex = 0;

        _folderBox = new TextBox { Text = defaultFolder, IsReadOnly = true };
        var pickBtn = new Button { Content = "Ändern …" };
        pickBtn.Click += async (_, _) =>
        {
            var f = await WindowHelper.PickFolderAsync(_owner, "Speicherort wählen");
            if (f is not null) _folderBox.Text = f;
        };

        var folderRow = new Grid { ColumnSpacing = 8 };
        folderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        folderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        folderRow.Children.Add(_folderBox);
        Grid.SetColumn(pickBtn, 1);
        folderRow.Children.Add(pickBtn);

        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(_titleBox);
        panel.Children.Add(_authorBox);
        panel.Children.Add(_langCombo);
        panel.Children.Add(new TextBlock { Text = "Speicherort", FontSize = 13 });
        panel.Children.Add(folderRow);
        Content = panel;

        PrimaryButtonClick += (_, args) =>
        {
            if (string.IsNullOrWhiteSpace(_titleBox.Text))
            {
                args.Cancel = true;
                _titleBox.PlaceholderText = "Bitte gib einen Buchtitel ein";
            }
        };
    }
}

public sealed class StartExperimentDialog : ContentDialog
{
    private readonly TextBox _nameBox;
    private readonly CheckBox _carryBox;

    public string ExperimentName => _nameBox.Text.Trim();
    public bool CarryChanges => _carryBox.IsChecked == true;

    public StartExperimentDialog(bool hasUnsavedChanges)
    {
        Title = "Neues Experiment starten";
        PrimaryButtonText = "Experiment starten";
        CloseButtonText = "Abbrechen";
        DefaultButton = ContentDialogButton.Primary;

        _nameBox = new TextBox
        {
            Header = "Name des Experiments",
            PlaceholderText = "z. B. Alternatives Ende, Ich-Perspektive …",
            MinWidth = 360
        };
        _carryBox = new CheckBox
        {
            Content = "Offene Änderungen mit ins Experiment nehmen",
            IsChecked = true,
            Visibility = hasUnsavedChanges ? Visibility.Visible : Visibility.Collapsed
        };

        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(new TextBlock
        {
            Text = "Ein Experiment ist eine eigene Fassung deines Buchs. Du kannst darin frei umschreiben, ohne deine Hauptfassung zu verändern.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.8
        });
        panel.Children.Add(_nameBox);
        panel.Children.Add(_carryBox);
        Content = panel;

        PrimaryButtonClick += (_, args) =>
        {
            if (string.IsNullOrWhiteSpace(_nameBox.Text))
                args.Cancel = true;
        };
    }
}

public sealed class AdoptExperimentDialog : ContentDialog
{
    private readonly BookSession _session;
    private readonly string _branch;
    private readonly RadioButton _wholeRadio;
    private readonly RadioButton _scenesRadio;
    private readonly StackPanel _scenesList = new() { Spacing = 4 };
    private readonly List<(string SceneId, CheckBox Box)> _sceneChecks = [];
    private readonly TextBlock _summaryText;

    public bool HasConflicts { get; private set; }

    public AdoptExperimentDialog(BookSession session, string branch)
    {
        _session = session;
        _branch = branch;
        Title = "Experiment in Hauptfassung übernehmen";
        PrimaryButtonText = "Übernehmen";
        CloseButtonText = "Abbrechen";
        DefaultButton = ContentDialogButton.Primary;

        _summaryText = new TextBlock { Text = "Lade Änderungen …", TextWrapping = TextWrapping.Wrap, Opacity = 0.8 };
        _wholeRadio = new RadioButton { Content = "Das ganze Experiment übernehmen", IsChecked = true, GroupName = "AdoptMode" };
        _scenesRadio = new RadioButton { Content = "Nur ausgewählte Szenen übernehmen", GroupName = "AdoptMode" };
        _scenesList.Visibility = Visibility.Collapsed;

        _wholeRadio.Checked += (_, _) => _scenesList.Visibility = Visibility.Collapsed;
        _scenesRadio.Checked += (_, _) => _scenesList.Visibility = Visibility.Visible;

        var panel = new StackPanel { Spacing = 10, MinWidth = 420 };
        panel.Children.Add(_summaryText);
        panel.Children.Add(_wholeRadio);
        panel.Children.Add(_scenesRadio);
        panel.Children.Add(new ScrollViewer { MaxHeight = 220, Content = _scenesList });
        Content = panel;

        Loaded += async (_, _) => await LoadChangesAsync();
        PrimaryButtonClick += OnAdoptClick;
    }

    private async Task LoadChangesAsync()
    {
        try
        {
            var changes = await _session.Book.ExperimentChangesAsync(_branch);
            _summaryText.Text = changes.IsEmpty
                ? "In diesem Experiment gibt es gegenüber der Hauptfassung noch keine neuen Änderungen."
                : $"{changes.Scenes.Count} geänderte Szene(n) gegenüber der Hauptfassung.";

            _scenesList.Children.Clear();
            _sceneChecks.Clear();
            foreach (var sc in changes.Scenes)
            {
                var cb = new CheckBox
                {
                    Content = $"{sc.Title} ({(sc.WordsDelta >= 0 ? "+" : "")}{sc.WordsDelta} Wörter)",
                    IsChecked = true
                };
                _sceneChecks.Add((sc.Id, cb));
                _scenesList.Children.Add(cb);
            }
            _scenesRadio.IsEnabled = _sceneChecks.Count > 0;
        }
        catch (Exception ex)
        {
            _summaryText.Text = ex.Message;
        }
    }

    private async void OnAdoptClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var deferral = args.GetDeferral();
        try
        {
            await _session.PersistAsync();
            if (_wholeRadio.IsChecked == true)
            {
                var res = await _session.Book.AdoptAsync(_branch);
                await _session.RefreshMetadataAsync();
                if (res is AdoptionResult.Conflicts)
                {
                    HasConflicts = true;
                }
                else if (res is AdoptionResult.Adopted)
                {
                    if (_session.SelectedSceneId is not null && _session.Editor is { IsReady: true } && _session.CurrentScene is not null)
                        await _session.Editor.LoadAsync(_session.CurrentScene.Body);
                    _session.ShowToast("Experiment in die Hauptfassung übernommen.");
                }
                else
                {
                    _session.ShowToast("Keine neuen Änderungen zu übernehmen.");
                }
            }
            else
            {
                var picked = _sceneChecks.Where(x => x.Box.IsChecked == true).Select(x => x.SceneId).ToList();
                if (picked.Count == 0) { args.Cancel = true; return; }
                await _session.Book.AdoptScenesAsync(picked, _branch);
                await _session.RefreshMetadataAsync();
                if (_session.SelectedSceneId is not null && _session.Editor is { IsReady: true } && _session.CurrentScene is not null)
                    await _session.Editor.LoadAsync(_session.CurrentScene.Body);
                _session.ShowToast($"{picked.Count} Szene(n) in die Hauptfassung übernommen.");
            }
        }
        catch (Exception ex)
        {
            args.Cancel = true;
            _summaryText.Text = ex.Message;
        }
        finally
        {
            deferral.Complete();
        }
    }
}

public sealed class MilestoneDialog : ContentDialog
{
    private readonly TextBox _nameBox;
    private readonly TextBox _noteBox;

    public string MilestoneName => _nameBox.Text.Trim();
    public string? Note => string.IsNullOrWhiteSpace(_noteBox.Text) ? null : _noteBox.Text.Trim();

    public MilestoneDialog()
    {
        Title = "Meilenstein setzen";
        PrimaryButtonText = "Meilenstein setzen";
        CloseButtonText = "Abbrechen";
        DefaultButton = ContentDialogButton.Primary;

        _nameBox = new TextBox { Header = "Name", PlaceholderText = "z. B. Erste Fassung, Vor Lektorat", MinWidth = 360 };
        _noteBox = new TextBox { Header = "Notiz (optional)", PlaceholderText = "Kurze Erinnerung zu diesem Stand …", AcceptsReturn = true, MinHeight = 72 };

        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(_nameBox);
        panel.Children.Add(_noteBox);
        Content = panel;

        PrimaryButtonClick += (_, args) =>
        {
            if (string.IsNullOrWhiteSpace(_nameBox.Text))
                args.Cancel = true;
        };
    }
}

public sealed class WelcomeTourDialog : ContentDialog
{
    public bool StartSampleRequested { get; private set; }

    public WelcomeTourDialog()
    {
        Title = "Willkommen bei Zadur";
        PrimaryButtonText = "Beispielbuch ansehen";
        CloseButtonText = "Loslegen";
        DefaultButton = ContentDialogButton.Close;

        var panel = new StackPanel { Spacing = 12, MaxWidth = 480 };
        var bullets = new[]
        {
            ("Dein Buch gehört dir", "Jedes Buch ist ein ganz normaler .crea-Ordner aus offenem Markdown und YAML – lesbar auf jedem System."),
            ("Verlauf ohne Ballast", "Zadur sichert beim Tippen automatisch und merkt sich alle Versionen (Strg+S) sowie 10-Minuten-Schnappschüsse."),
            ("Experimente statt Kopien", "Probiere alternative Enden oder Perspektiven in einem Experiment aus und übernimm später gezielt, was dir gefällt."),
            ("Wiki, Zeitleiste & Export", "Verwalte Figuren und Orte im Wiki, behalte Rückblenden im Blick und exportiere als PDF, ePUB, Word, ODT oder Markdown.")
        };

        foreach (var (head, desc) in bullets)
        {
            panel.Children.Add(new StackPanel
            {
                Spacing = 2,
                Children =
                {
                    new TextBlock { Text = head, FontWeight = FontWeights.SemiBold, FontSize = 14 },
                    new TextBlock { Text = desc, TextWrapping = TextWrapping.Wrap, Opacity = 0.8, FontSize = 13 }
                }
            });
        }
        Content = panel;

        PrimaryButtonClick += (_, _) => StartSampleRequested = true;
    }
}

public sealed class ImportReportDialog : ContentDialog
{
    public ImportReportDialog(ImportReport report)
    {
        Title = $"Ordner importiert: {report.Title}";
        CloseButtonText = "OK";
        DefaultButton = ContentDialogButton.Close;

        var panel = new StackPanel { Spacing = 10, MaxWidth = 460 };
        panel.Children.Add(new TextBlock
        {
            Text = $"{report.Chapters} Kapitel und {report.Scenes} Szene(n) wurden erfolgreich als Zadur-Buch angelegt.",
            TextWrapping = TextWrapping.Wrap
        });

        if (report.Warnings.Count > 0)
        {
            panel.Children.Add(new TextBlock { Text = "Hinweise:", FontWeight = FontWeights.SemiBold });
            foreach (var w in report.Warnings.Take(12))
                panel.Children.Add(new TextBlock { Text = "• " + w, TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Opacity = 0.82 });
        }
        Content = new ScrollViewer { MaxHeight = 340, Content = panel };
    }
}

public sealed class ProblemReportDialog : ContentDialog
{
    public ProblemReportDialog(DiagnosticsLog diagnostics, BookSession? session)
    {
        Title = "Problembericht";
        PrimaryButtonText = "In Zwischenablage kopieren";
        CloseButtonText = "Schließen";
        DefaultButton = ContentDialogButton.Primary;

        var summary = diagnostics.BuildTechnicalSummary(AppViewModel.Shared.Settings, session?.Book, session?.CurrentBranch);
        var box = new TextBox
        {
            Text = summary,
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas, monospace"),
            FontSize = 12,
            MinWidth = 460,
            MinHeight = 240
        };

        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock
        {
            Text = "Dieser Bericht enthält keine Buchtitel, Texte oder persönlichen Pfade – nur technische Eckdaten für die Fehlersuche.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.78,
            FontSize = 12.5
        });
        panel.Children.Add(box);
        Content = panel;

        PrimaryButtonClick += (_, _) =>
        {
            var pkg = new DataPackage();
            pkg.SetText(summary);
            Clipboard.SetContent(pkg);
        };
    }
}

public sealed class AboutDialog : ContentDialog
{
    public AboutDialog()
    {
        Title = "Über Zadur";
        CloseButtonText = "OK";
        DefaultButton = ContentDialogButton.Close;

        var panel = new StackPanel { Spacing = 10, MaxWidth = 420 };
        panel.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            Children =
            {
                new Image { Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri("ms-appx:///Assets/ZadurLogo.png")), Width = 48, Height = 48 },
                new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new TextBlock { Text = "Zadur für Windows", FontSize = 18, FontWeight = FontWeights.SemiBold },
                        new TextBlock { Text = "Version 1.2.0 (.NET 10 · WinUI 3)", FontSize = 12.5, Opacity = 0.75 }
                    }
                }
            }
        });
        panel.Children.Add(new TextBlock
        {
            Text = "Ein offenes Schreibprogramm für lange Texte mit vollständigem Verlauf, Experimenten, Wiki, Zeitleiste, kryptografischer Signatur und RFC-3161-Zeitstempeln.\n\nKompatibel mit dem offenen Crea-Buchformat (.crea / .stet).",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13
        });
        panel.Children.Add(new TextBlock
        {
            Text = "Lizenz: GNU GPL v3 · Basierend auf CodeMirror 6, Pandoc, Typst und Git.",
            FontSize = 12,
            Opacity = 0.7,
            TextWrapping = TextWrapping.Wrap
        });
        Content = panel;
    }
}
