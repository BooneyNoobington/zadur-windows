using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zadur.App.Services;
using Zadur.App.ViewModels;
using Zadur.Core.Books;
using Zadur.Core.Model;
using Zadur.Core.Zip;

namespace Zadur.App.Views.Dialogs;

public sealed class ExportDialog : ContentDialog
{
    private readonly Window _owner;
    private readonly BookSession _session;
    private readonly ComboBox _formatCombo;
    private readonly ComboBox _quotesCombo;
    private readonly CheckBox _wordCommentsBox;
    private readonly TextBlock _formatDetail;
    private readonly StackPanel _toolsNoticePanel = new() { Spacing = 8 };
    private readonly StackPanel _resultPanel = new() { Spacing = 8, Visibility = Visibility.Collapsed };
    private readonly ProgressBar _progressBar = new() { Minimum = 0, Maximum = 100, Visibility = Visibility.Collapsed };
    private readonly TextBlock _statusText = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12.5 };

    private static readonly ExportFormat[] Formats = Enum.GetValues<ExportFormat>();
    private static readonly ExportQuotes[] QuoteChoices = Enum.GetValues<ExportQuotes>();

    public string? ExportProofCommit { get; private set; }

    public ExportDialog(Window owner, BookSession session)
    {
        _owner = owner;
        _session = session;

        Title = "Buch exportieren";
        PrimaryButtonText = "Exportieren …";
        CloseButtonText = "Schließen";
        DefaultButton = ContentDialogButton.Primary;

        _formatCombo = new ComboBox { Header = "Format", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var f in Formats) _formatCombo.Items.Add(f.Label());
        _formatCombo.SelectedIndex = 0;

        _formatDetail = new TextBlock { FontSize = 12, Opacity = 0.75, TextWrapping = TextWrapping.Wrap };

        _quotesCombo = new ComboBox { Header = "Anführungszeichen", HorizontalAlignment = HorizontalAlignment.Stretch };
        _quotesCombo.Items.Add("»Buchdruck« (Guillemets)");
        _quotesCombo.Items.Add("„Deutsch“");
        _quotesCombo.Items.Add("“English”");
        _quotesCombo.Items.Add("Unverändert lassen");
        var defaultQ = ExportQuotesExtensions.FromQuoteStyle(session.Book.Manifest.EffectiveQuoteStyle);
        _quotesCombo.SelectedIndex = Array.IndexOf(QuoteChoices, defaultQ);

        _wordCommentsBox = new CheckBox { Content = "Kommentare als Word-/LibreOffice-Kommentare mitnehmen" };

        _formatCombo.SelectionChanged += (_, _) => RefreshFormatUI();

        var panel = new StackPanel { Spacing = 12, MinWidth = 440 };
        panel.Children.Add(_formatCombo);
        panel.Children.Add(_formatDetail);
        panel.Children.Add(_quotesCombo);
        panel.Children.Add(_wordCommentsBox);
        panel.Children.Add(_toolsNoticePanel);
        panel.Children.Add(_progressBar);
        panel.Children.Add(_statusText);
        panel.Children.Add(_resultPanel);
        Content = panel;

        RefreshFormatUI();
        PrimaryButtonClick += OnExportClick;
    }

    private ExportFormat SelectedFormat => Formats[Math.Max(0, _formatCombo.SelectedIndex)];
    private ExportQuotes SelectedQuotes => QuoteChoices[Math.Max(0, _quotesCombo.SelectedIndex)];

    private void RefreshFormatUI()
    {
        var fmt = SelectedFormat;
        _formatDetail.Text = fmt.Detail();
        _wordCommentsBox.Visibility = fmt.SupportsWordComments() ? Visibility.Visible : Visibility.Collapsed;

        _toolsNoticePanel.Children.Clear();
        var missing = Exporter.MissingTools(fmt);
        if (missing.Count > 0)
        {
            var mb = ExportTools.DownloadSize(missing) / 1_000_000.0;
            _toolsNoticePanel.Children.Add(new TextBlock
            {
                Text = $"Für {fmt.Label()} wird {string.Join(" und ", missing)} benötigt (ca. {mb:F0} MB, einmaliger Download mit SHA-256-Prüfung).",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12.5
            });
            var installBtn = new Button { Content = $"{string.Join(" & ", missing)} jetzt laden" };
            installBtn.Click += async (_, _) => await InstallToolsAsync(missing, installBtn);
            _toolsNoticePanel.Children.Add(installBtn);
            IsPrimaryButtonEnabled = false;
        }
        else
        {
            IsPrimaryButtonEnabled = true;
        }
    }

    private async Task InstallToolsAsync(List<string> missing, Button btn)
    {
        btn.IsEnabled = false;
        _progressBar.Visibility = Visibility.Visible;
        _progressBar.Value = 0;
        _statusText.Text = "Lade Export-Werkzeuge und prüfe SHA-256-Prüfsumme …";

        try
        {
            await ExportTools.InstallAsync(missing, p =>
            {
                DispatcherQueue.TryEnqueue(() => _progressBar.Value = Math.Clamp(p * 100.0, 0, 100));
            });
            _statusText.Text = "Export-Werkzeuge installiert.";
            _progressBar.Visibility = Visibility.Collapsed;
            RefreshFormatUI();
        }
        catch (Exception ex)
        {
            _statusText.Text = $"Download fehlgeschlagen: {ex.Message}";
            _progressBar.Visibility = Visibility.Collapsed;
            btn.IsEnabled = true;
        }
    }

    private async void OnExportClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true; // keep dialog open to display result & open/proof actions
        var deferral = args.GetDeferral();
        try
        {
            var fmt = SelectedFormat;
            var ext = "." + fmt.FileExtension();
            var savePath = await WindowHelper.PickSaveFileAsync(
                _owner,
                WindowHelper.SanitizeFileName(_session.Book.Manifest.Title),
                fmt.Label(),
                [ext]);
            if (savePath is null) return;

            IsPrimaryButtonEnabled = false;
            _progressBar.IsIndeterminate = true;
            _progressBar.Visibility = Visibility.Visible;
            _statusText.Text = "Exportiere …";
            _resultPanel.Visibility = Visibility.Collapsed;
            _resultPanel.Children.Clear();

            var opts = new ExportOptions(fmt, SelectedQuotes, _wordCommentsBox.IsChecked == true);
            var res = await Exporter.ExportAsync(_session.Book, opts, savePath);
            await _session.RefreshMetadataAsync();

            _progressBar.Visibility = Visibility.Collapsed;
            _progressBar.IsIndeterminate = false;
            _statusText.Text = $"Exportiert ({res.Stamp.Words:N0} Wörter): {res.FilePath}";

            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var openBtn = new Button { Content = "Datei öffnen" };
            openBtn.Click += (_, _) => WindowHelper.OpenWithDefaultApp(res.FilePath);
            var expBtn = new Button { Content = "Im Explorer zeigen" };
            expBtn.Click += (_, _) => WindowHelper.OpenInExplorer(res.FilePath);
            var proofBtn = new Button { Content = "Nachweis zu diesem Stand …" };
            proofBtn.Click += (_, _) =>
            {
                ExportProofCommit = res.Stamp.Commit;
                Hide();
            };

            row.Children.Add(openBtn);
            row.Children.Add(expBtn);
            row.Children.Add(proofBtn);
            _resultPanel.Children.Add(row);
            _resultPanel.Visibility = Visibility.Visible;
            IsPrimaryButtonEnabled = true;
        }
        catch (Exception ex)
        {
            _progressBar.Visibility = Visibility.Collapsed;
            _progressBar.IsIndeterminate = false;
            _statusText.Text = $"Export fehlgeschlagen: {ex.Message}";
            IsPrimaryButtonEnabled = true;
        }
        finally
        {
            deferral.Complete();
        }
    }
}

public sealed class BackupDialog : ContentDialog
{
    private readonly Window _owner;
    private readonly BookSession _session;
    private readonly StackPanel _listPanel = new() { Spacing = 6 };
    private readonly TextBox _folderBox;
    private readonly TextBlock _statusText = new() { FontSize = 12, Opacity = 0.78, TextWrapping = TextWrapping.Wrap };

    public BackupDialog(Window owner, BookSession session)
    {
        _owner = owner;
        _session = session;

        Title = $"Backups – {session.Book.Manifest.Title}";
        PrimaryButtonText = "Jetzt Backup erstellen";
        CloseButtonText = "Schließen";
        DefaultButton = ContentDialogButton.Primary;

        var panel = new StackPanel { Spacing = 12, MinWidth = 480 };
        panel.Children.Add(new TextBlock { Text = BackupUtil.Explanation, TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Opacity = 0.8 });

        // Auto backup switch
        var autoSwitch = new ToggleSwitch
        {
            Header = "Automatisches tägliches Backup",
            IsOn = session.LocalState.AutoBackup
        };
        autoSwitch.Toggled += (_, _) =>
        {
            session.LocalState.AutoBackup = autoSwitch.IsOn;
            session.LocalState.Save(session.Book.DirectoryPath);
        };
        panel.Children.Add(autoSwitch);

        // Backup folder selector
        _folderBox = new TextBox { Text = session.LocalState.BackupFolder, IsReadOnly = true };
        var pickBtn = new Button { Content = "Ordner …" };
        pickBtn.Click += async (_, _) =>
        {
            var f = await WindowHelper.PickFolderAsync(_owner, "Backup-Ordner wählen");
            if (f is null) return;
            session.LocalState.BackupFolder = f;
            session.LocalState.Save(session.Book.DirectoryPath);
            _folderBox.Text = f;
            RefreshList();
        };

        var folderRow = new Grid { ColumnSpacing = 8 };
        folderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        folderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        folderRow.Children.Add(_folderBox);
        Grid.SetColumn(pickBtn, 1);
        folderRow.Children.Add(pickBtn);
        panel.Children.Add(folderRow);

        panel.Children.Add(_statusText);
        panel.Children.Add(new TextBlock { Text = "Vorhandene Backups", FontWeight = FontWeights.SemiBold, FontSize = 13 });
        panel.Children.Add(new ScrollViewer { MaxHeight = 230, Content = _listPanel });
        Content = panel;

        RefreshList();
        PrimaryButtonClick += OnCreateBackupClick;
    }

    private void RefreshList()
    {
        _listPanel.Children.Clear();
        var items = BackupUtil.List(_session.LocalState.BackupFolder, _session.Book.Manifest.Title, _session.Book.DirectoryPath);
        if (items.Count == 0)
        {
            _listPanel.Children.Add(new TextBlock { Text = "Noch keine Backups in diesem Ordner.", Opacity = 0.65, FontSize = 12.5 });
            return;
        }

        foreach (var b in items)
        {
            var info = b;
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            row.Children.Add(new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = info.FileName, FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                    new TextBlock { Text = $"{info.Date:dd.MM.yyyy HH:mm} · {info.Size / 1024.0:F0} KB", FontSize = 11.5, Opacity = 0.7 }
                }
            });

            var verifyBtn = new Button { Content = "Prüfen", FontSize = 12, Padding = new Thickness(8, 3, 8, 3) };
            verifyBtn.Click += async (_, _) =>
            {
                try
                {
                    await Task.Run(() => BackupUtil.Verify(info.Path));
                    _statusText.Text = $"✓ Backup „{info.FileName}“ ist vollständig und unbeschädigt.";
                }
                catch (Exception ex) { _statusText.Text = $"Fehler: {ex.Message}"; }
            };
            Grid.SetColumn(verifyBtn, 1);
            row.Children.Add(verifyBtn);

            var explorerBtn = new Button { Content = "Explorer", FontSize = 12, Padding = new Thickness(8, 3, 8, 3) };
            explorerBtn.Click += (_, _) => WindowHelper.OpenInExplorer(info.Path);
            Grid.SetColumn(explorerBtn, 2);
            row.Children.Add(explorerBtn);

            _listPanel.Children.Add(row);
        }
    }

    private async void OnCreateBackupClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        var deferral = args.GetDeferral();
        try
        {
            await _session.PersistAsync();
            var folder = _session.LocalState.BackupFolder;
            Directory.CreateDirectory(folder);
            var zip = BackupUtil.FreeFile(folder, _session.Book.Manifest.Title, _session.Book.DirectoryPath);
            await Task.Run(() =>
            {
                BackupUtil.Create(_session.Book.DirectoryPath, zip);
                BackupUtil.Verify(zip);
                BackupUtil.Rotate(folder, _session.Book.Manifest.Title, _session.Book.DirectoryPath, _session.LocalState.BackupKeep);
            });
            _statusText.Text = $"✓ Backup erstellt und geprüft: {Path.GetFileName(zip)}";
            RefreshList();
        }
        catch (Exception ex)
        {
            _statusText.Text = $"Backup fehlgeschlagen: {ex.Message}";
        }
        finally
        {
            deferral.Complete();
        }
    }
}
