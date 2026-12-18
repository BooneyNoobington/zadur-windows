using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zadur.App.Services;
using Zadur.App.ViewModels;
using Zadur.App.Views.Dialogs;
using Zadur.Core.Books;
using Zadur.Core.Crypto;
using Zadur.Core.Model;

namespace Zadur.App.Views;

public sealed partial class MainWindow : Window
{
    private readonly AppViewModel _vm = AppViewModel.Shared;
    private bool _closingConfirmed;

    public MainWindow()
    {
        InitializeComponent();
        MenuSettings.KeyboardAccelerators.Add(new Microsoft.UI.Xaml.Input.KeyboardAccelerator
        {
            Modifiers = Windows.System.VirtualKeyModifiers.Control,
            Key = (Windows.System.VirtualKey)188 // VK_OEM_COMMA (Strg+,)
        });
        WindowHelper.ConfigureWindow(this, "Zadur", 1320, 860, extendTitleBar: true);
        SetTitleBar(AppTitleBar);

        _vm.PropertyChanged += OnAppViewModelPropertyChanged;
        _vm.SessionChanged += OnSessionChanged;
        _vm.ErrorOccurred += OnErrorOccurred;

        WireWelcomeEvents();
        WireWorkspaceEvents();

        Closed += OnWindowClosed;
    }

    private void WireWelcomeEvents()
    {
        Welcome.NewBookRequested += async () => await ShowNewBookDialogAsync();
        Welcome.OpenBookRequested += async () => await OpenBookPickerAsync();
        Welcome.ImportFolderRequested += async () => await ImportFolderFlowAsync();
        Welcome.CloneBookRequested += async () => await ShowCloneDialogAsync();
        Welcome.RestoreBackupRequested += async () => await RestoreBackupFlowAsync();
        Welcome.SampleBookRequested += async () => await _vm.CreateAndOpenSampleBookAsync();
        Welcome.TourRequested += async () => await ShowWelcomeTourAsync();
        Welcome.HelpRequested += OpenHelpWindow;

        Welcome.OpenCardRequested += async card =>
        {
            if (!card.Exists)
            {
                var remove = await WindowHelper.ConfirmAsync(
                    RootGrid.XamlRoot,
                    "Buch nicht gefunden",
                    $"„{card.Title}“ liegt nicht mehr unter:\n{card.Path}\n\nAus der Liste entfernen?",
                    "Aus Liste entfernen");
                if (remove)
                {
                    _vm.Settings.RemoveRecentBook(card.Path);
                    _vm.RefreshShelf();
                }
                return;
            }
            await _vm.OpenBookAsync(card.Path);
        };
        Welcome.ChooseCoverRequested += async card =>
        {
            var img = await WindowHelper.PickOpenFileAsync(this, [".jpg", ".jpeg", ".png", ".webp", ".bmp"]);
            if (img is not null) _vm.SetShelfCover(card.Path, img);
        };
        Welcome.RemoveCoverRequested += card => _vm.RemoveShelfCover(card.Path);
        Welcome.RemoveCardRequested += card =>
        {
            _vm.Settings.RemoveRecentBook(card.Path);
            _vm.RefreshShelf();
        };
        Welcome.CoverDropped += (card, imgPath) => _vm.SetShelfCover(card.Path, imgPath);
    }

    private void WireWorkspaceEvents()
    {
        Workspace.StartExperimentRequested += async () => await ShowStartExperimentDialogAsync();
        Workspace.AdoptExperimentRequested += async branch => await ShowAdoptDialogAsync(branch);
        Workspace.SetMilestoneRequested += async () => await ShowMilestoneDialogAsync();
        Workspace.OpenWikiRequested += () => OpenWikiWindow(null);
        Workspace.OpenWikiEntryRequested += id => OpenWikiWindow(id);
        Workspace.CreateWikiEntryRequested += (name, kind) => CreateAndOpenWikiEntry(name, kind);
        Workspace.OpenHistoryGraphRequested += OpenHistoryGraphWindow;
        Workspace.OpenExportRequested += async () => await ShowExportDialogAsync();
        Workspace.OpenServerRequested += async () => await ShowServerDialogAsync();
        Workspace.OpenBackupsRequested += async () => await ShowBackupDialogAsync();
        Workspace.ExportProofRequested += async commit => await ExportProofFlowAsync(commit);
        Workspace.NewFeedbackRequested += async () => await ShowNewFeedbackDialogAsync();
        Workspace.ImportWordRequested += async () => await ShowImportWordDialogAsync();
        Workspace.OpenConflictsRequested += OpenConflictsWindow;
        Workspace.FocusModeChanged += focus =>
        {
            MainMenuBar.Visibility = focus ? Visibility.Collapsed : Visibility.Visible;
        };
    }

    private void OnAppViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (e.PropertyName is nameof(AppViewModel.ShelfCards))
                Welcome.RebuildShelves();

            if (e.PropertyName is nameof(AppViewModel.IsBusy) or nameof(AppViewModel.BusyMessage))
            {
                BusyOverlay.Visibility = _vm.IsBusy ? Visibility.Visible : Visibility.Collapsed;
                BusyText.Text = _vm.BusyMessage ?? string.Empty;
            }
        });
    }

    private void OnSessionChanged(BookSession? session)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                App.Windows.CloseBookWindows();
                Workspace.BindSession(session);

                var open = session is not null;
                Welcome.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
                Workspace.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                MainMenuBar.Visibility = Visibility.Visible;

                UpdateBookMenuEnabled(open);
                UpdateTitleBar(session);

                if (session is not null)
                {
                    session.ErrorOccurred += OnErrorOccurred;
                    session.PropertyChanged += (_, args) =>
                    {
                        if (args.PropertyName is nameof(BookSession.BranchName) or nameof(BookSession.IsOnExperiment))
                            DispatcherQueue.TryEnqueue(() => UpdateTitleBar(session));
                    };
                }
                else
                {
                    Welcome.RebuildShelves();
                }
            }
            catch (Exception ex)
            {
                _vm.RaiseError($"Ansicht konnte nicht aktualisiert werden: {ex}");
            }
        });
    }

    private void UpdateTitleBar(BookSession? session)
    {
        if (session is null)
        {
            Title = "Zadur";
            TitleBarText.Text = "Zadur";
            TitleExperimentBadge.Visibility = Visibility.Collapsed;
            return;
        }

        var bookTitle = session.Book.Manifest.Title;
        Title = $"{bookTitle} – Zadur";
        AppWindow.Title = Title;
        TitleBarText.Text = $"{bookTitle} — Zadur";
        if (session.IsOnExperiment)
        {
            TitleExperimentText.Text = $"Experiment: {session.BranchName}";
            TitleExperimentBadge.Visibility = Visibility.Visible;
        }
        else
        {
            TitleExperimentBadge.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateBookMenuEnabled(bool open)
    {
        MenuSaveVersion.IsEnabled = open;
        MenuSaveAs.IsEnabled = open;
        MenuExport.IsEnabled = open;
        MenuOpenExplorer.IsEnabled = open;
        MenuCloseBook.IsEnabled = open;
        MenuFind.IsEnabled = open;
        MenuReplace.IsEnabled = open;
        MenuFindNext.IsEnabled = open;
        MenuFindPrev.IsEnabled = open;
        MenuSpelling.IsEnabled = open;
        MenuAlignQuotes.IsEnabled = open;
        MenuItalic.IsEnabled = open;
        MenuBold.IsEnabled = open;
        MenuQuote.IsEnabled = open;
        MenuComment.IsEnabled = open;
        MenuTodo.IsEnabled = open;
        MenuWiki.IsEnabled = open;
        MenuTimeline.IsEnabled = open;
        MenuStats.IsEnabled = open;
        MenuFeedback.IsEnabled = open;
        MenuWordFeedback.IsEnabled = open;
        MenuBackups.IsEnabled = open;
        MenuServer.IsEnabled = open;
        MenuProof.IsEnabled = open;
        MenuHistoryGraph.IsEnabled = open;
        MenuStartExperiment.IsEnabled = open;
        MenuSetMilestone.IsEnabled = open;
        MenuSyncNow.IsEnabled = open;
        MenuToggleNav.IsEnabled = open;
        MenuToggleInspector.IsEnabled = open;
        MenuToggleComments.IsEnabled = open;
        MenuFocusMode.IsEnabled = open;
    }

    private void OnErrorOccurred(string message)
    {
        DispatcherQueue.TryEnqueue(async () =>
        {
            if (RootGrid.XamlRoot is null) return;
            try
            {
                await WindowHelper.ShowMessageAsync(RootGrid.XamlRoot, "Hinweis", message);
            }
            catch { /* dialog already open */ }
        });
    }

    private async void OnWindowClosed(object sender, WindowEventArgs args)
    {
        if (!_closingConfirmed && _vm.Session is not null)
        {
            args.Handled = true;
            _closingConfirmed = true;
            await _vm.CloseBookAsync();
            App.Windows.CloseAll();
            Close();
            return;
        }
        App.Windows.CloseAll();
    }

    // -------------------------------------------------------------------------
    // Dialogs & Secondary Windows

    public async Task ShowWelcomeTourIfNeededAsync()
    {
        if (_vm.Settings.WelcomeShown) return;
        await ShowWelcomeTourAsync();
        _vm.Settings.WelcomeShown = true;
        _vm.Settings.Save();
    }

    private async Task ShowWelcomeTourAsync()
    {
        var dlg = new WelcomeTourDialog();
        await WindowHelper.ShowDialogAsync(RootGrid.XamlRoot, dlg);
        if (dlg.StartSampleRequested)
            await _vm.CreateAndOpenSampleBookAsync();
    }

    private async Task ShowNewBookDialogAsync()
    {
        var dlg = new NewBookDialog(this, _vm.Settings.BooksFolder);
        if (await WindowHelper.ShowDialogAsync(RootGrid.XamlRoot, dlg) == ContentDialogResult.Primary)
            await _vm.CreateNewBookAsync(dlg.DestinationDir, dlg.BookTitle, dlg.AuthorName, dlg.BookLanguage);
    }

    private async Task OpenBookPickerAsync()
    {
        var folder = await WindowHelper.PickFolderAsync(this, "Buch-Ordner öffnen");
        if (folder is not null)
            await _vm.OpenBookAsync(folder);
    }

    private async Task ImportFolderFlowAsync()
    {
        var source = await WindowHelper.PickFolderAsync(this, "Ordner zum Importieren wählen");
        if (source is null) return;
        var baseName = Path.GetFileName(source.TrimEnd(Path.DirectorySeparatorChar));
        var dest = Path.Combine(_vm.Settings.BooksFolder, $"{baseName}{Book.FileExtension}");
        var n = 2;
        while (Directory.Exists(dest)) dest = Path.Combine(_vm.Settings.BooksFolder, $"{baseName} {n++}{Book.FileExtension}");

        var report = await _vm.ImportFolderAsync(source, dest);
        if (report is not null)
        {
            var dlg = new ImportReportDialog(report);
            await WindowHelper.ShowDialogAsync(RootGrid.XamlRoot, dlg);
        }
    }

    private async Task ShowCloneDialogAsync()
    {
        var dlg = new CloneDialog(this, _vm.Settings.BooksFolder);
        if (await WindowHelper.ShowDialogAsync(RootGrid.XamlRoot, dlg) == ContentDialogResult.Primary)
            await _vm.CloneBookAsync(dlg.ServerUrl, dlg.DestinationDir, dlg.SelectedKey, dlg.Login);
    }

    private async Task RestoreBackupFlowAsync()
    {
        var zip = await WindowHelper.PickOpenFileAsync(this, [".zip"]);
        if (zip is null) return;
        var target = await WindowHelper.PickFolderAsync(this, "Zielordner wählen");
        if (target is null) return;
        await _vm.RestoreBackupAsync(zip, target);
    }

    private async Task ShowStartExperimentDialogAsync()
    {
        if (_vm.Session is null) return;
        var dlg = new StartExperimentDialog(_vm.Session.HasChangesSinceVersion);
        if (await WindowHelper.ShowDialogAsync(RootGrid.XamlRoot, dlg) == ContentDialogResult.Primary)
        {
            try
            {
                await _vm.Session.PersistAsync();
                await _vm.Session.Book.StartExperimentAsync(dlg.ExperimentName, dlg.CarryChanges);
                await _vm.Session.RefreshMetadataAsync();
                if (_vm.Session.SelectedSceneId is not null)
                    await _vm.Session.SelectSceneAsync(_vm.Session.SelectedSceneId);
                _vm.Session.ShowToast($"Experiment „{dlg.ExperimentName}“ gestartet.");
            }
            catch (Exception ex) { _vm.Session.RaiseError(ex.Message); }
        }
    }

    private async Task ShowAdoptDialogAsync(string? branch)
    {
        if (_vm.Session is null) return;
        var targetBranch = branch ?? _vm.Session.CurrentBranch;
        var dlg = new AdoptExperimentDialog(_vm.Session, targetBranch);
        if (await WindowHelper.ShowDialogAsync(RootGrid.XamlRoot, dlg) == ContentDialogResult.Primary)
        {
            if (dlg.HasConflicts)
                OpenConflictsWindow();
        }
    }

    private async Task ShowMilestoneDialogAsync()
    {
        if (_vm.Session is null) return;
        var dlg = new MilestoneDialog();
        if (await WindowHelper.ShowDialogAsync(RootGrid.XamlRoot, dlg) == ContentDialogResult.Primary)
        {
            try
            {
                await _vm.Session.PersistAsync();
                var ms = await _vm.Session.Book.SetMilestoneAsync(dlg.MilestoneName, dlg.Note);
                await _vm.Session.RefreshMetadataAsync();
                _vm.Session.ShowToast($"Meilenstein „{ms.Name}“ gesetzt.");
            }
            catch (Exception ex) { _vm.Session.RaiseError(ex.Message); }
        }
    }

    private async Task ShowExportDialogAsync()
    {
        if (_vm.Session is null) return;
        await _vm.Session.PersistAsync();
        var dlg = new ExportDialog(this, _vm.Session);
        await WindowHelper.ShowDialogAsync(RootGrid.XamlRoot, dlg);
        if (dlg.ExportProofCommit is { } commit)
            await ExportProofFlowAsync(commit);
    }

    private async Task ShowServerDialogAsync()
    {
        if (_vm.Session is null) return;
        var dlg = new ServerDialog(_vm.Session);
        await WindowHelper.ShowDialogAsync(RootGrid.XamlRoot, dlg);
        await _vm.Session.RefreshMetadataAsync();
    }

    private async Task ShowBackupDialogAsync()
    {
        if (_vm.Session is null) return;
        var dlg = new BackupDialog(this, _vm.Session);
        await WindowHelper.ShowDialogAsync(RootGrid.XamlRoot, dlg);
    }

    private async Task ShowNewFeedbackDialogAsync()
    {
        if (_vm.Session is null) return;
        var dlg = new NewFeedbackDialog(this, _vm.Session);
        if (await WindowHelper.ShowDialogAsync(RootGrid.XamlRoot, dlg) == ContentDialogResult.Primary)
        {
            _vm.Session.RefreshFeedback();
            Workspace.ToggleInspector(selectTab: 3);
            await _vm.Session.RefreshMetadataAsync();
        }
    }

    private async Task ShowImportWordDialogAsync()
    {
        if (_vm.Session is null) return;
        var dlg = new ImportWordDialog(this, _vm.Session);
        if (await WindowHelper.ShowDialogAsync(RootGrid.XamlRoot, dlg) == ContentDialogResult.Primary)
        {
            _vm.Session.RefreshFeedback();
            Workspace.ToggleInspector(selectTab: 3);
            await _vm.Session.RefreshMetadataAsync();
        }
    }

    private async Task ExportProofFlowAsync(string? commitHash)
    {
        if (_vm.Session is null) return;
        var rev = commitHash ?? _vm.Session.LastVersionCommit ?? "HEAD";
        var suggested = $"{WindowHelper.SanitizeFileName(_vm.Session.Book.Manifest.Title)}-Nachweis";
        var zipPath = await WindowHelper.PickSaveFileAsync(this, suggested, "ZIP-Archiv (Nachweis)", [".zip"]);
        if (zipPath is null) return;

        _vm.SetBusy("Erstelle Urheber-Nachweis …");
        var tempProofDir = Path.Combine(Path.GetTempPath(), $"zadur-proof-{Guid.NewGuid():N}");
        try
        {
            await _vm.Session.PersistAsync();
            var book = _vm.Session.Book;
            var resolved = await book.Git.ResolveAsync(rev) ?? rev;
            var allStamps = await book.Stamps.AllAsync();
            var stamps = allStamps.TryGetValue(resolved, out var list) ? list : [];
            var sigs = await book.SignaturesOfAsync([resolved]);
            sigs.TryGetValue(resolved, out var versionSig);

            Proof.Signer? proofSigner = null;
            if (Core.Platform.Signing.Current is { } setup)
            {
                proofSigner = new Proof.Signer(
                    setup.Label,
                    filePath => Core.Platform.Signing.SignDetachedAsync(filePath, setup));
            }

            await Proof.WriteVersionAsync(
                resolved,
                new Proof.Source(book.Manifest.Title, book.Manifest.Authors, book.Stamps),
                stamps,
                proofSigner,
                versionSig,
                tempProofDir);

            await Task.Run(() => Core.Zip.BackupUtil.PackFolder(tempProofDir, Path.GetFileNameWithoutExtension(zipPath), zipPath));
            _vm.SetBusy(null);
            if (await WindowHelper.ConfirmAsync(RootGrid.XamlRoot, "Nachweis erstellt", $"Das Nachweis-Archiv wurde gespeichert:\n{zipPath}", "Im Explorer anzeigen", "OK"))
                WindowHelper.OpenInExplorer(zipPath);
        }
        catch (Exception ex)
        {
            _vm.SetBusy(null);
            _vm.RaiseError(ex.Message);
        }
        finally
        {
            try { if (Directory.Exists(tempProofDir)) Directory.Delete(tempProofDir, recursive: true); } catch { }
        }
    }

    private void OpenWikiWindow(string? selectEntryId)
    {
        if (_vm.Session is null) return;
        var win = App.Windows.ShowOrActivate("wiki", bookScoped: true, () => new WikiWindow(_vm.Session));
        if (!string.IsNullOrEmpty(selectEntryId))
            win.SelectEntry(selectEntryId);
    }

    private async void CreateAndOpenWikiEntry(string name, WikiKind kind)
    {
        if (_vm.Session is null) return;
        var entry = _vm.Session.Book.Wiki.Create(name, kind);
        await _vm.Session.ReloadWikiAsync();
        OpenWikiWindow(entry.Id);
    }

    private void OpenHistoryGraphWindow()
    {
        if (_vm.Session is null) return;
        App.Windows.ShowOrActivate("history-graph", bookScoped: true, () => new HistoryGraphWindow(_vm.Session, async hash => await ExportProofFlowAsync(hash)));
    }

    private void OpenTimelineWindow()
    {
        if (_vm.Session is null) return;
        App.Windows.ShowOrActivate("timeline", bookScoped: true, () => new TimelineWindow(_vm.Session));
    }

    private void OpenStatsWindow()
    {
        if (_vm.Session is null) return;
        App.Windows.ShowOrActivate("stats", bookScoped: true, () => new StatsWindow(_vm.Session));
    }

    private void OpenSpellingWindow()
    {
        if (_vm.Session is null) return;
        App.Windows.ShowOrActivate("spelling", bookScoped: true, () => new SpellingWindow(_vm.Session));
    }

    private void OpenConflictsWindow()
    {
        if (_vm.Session is null) return;
        App.Windows.ShowOrActivate("conflicts", bookScoped: true, () => new ConflictResolutionWindow(_vm.Session));
    }

    private void OpenHelpWindow() =>
        App.Windows.ShowOrActivate("help", bookScoped: false, () => new HelpWindow());

    private void OpenSettingsWindow() =>
        App.Windows.ShowOrActivate("settings", bookScoped: false, () => new SettingsWindow(async () => await Workspace.ApplyEditorSettingsAsync()));

    // -------------------------------------------------------------------------
    // MenuBar Click Handlers

    private async void OnNewBook(object sender, RoutedEventArgs e) => await ShowNewBookDialogAsync();
    private async void OnOpenBook(object sender, RoutedEventArgs e) => await OpenBookPickerAsync();
    private async void OnImportFolder(object sender, RoutedEventArgs e) => await ImportFolderFlowAsync();
    private async void OnCloneBook(object sender, RoutedEventArgs e) => await ShowCloneDialogAsync();
    private async void OnRestoreBackup(object sender, RoutedEventArgs e) => await RestoreBackupFlowAsync();
    private async void OnSaveVersion(object sender, RoutedEventArgs e) { if (_vm.Session is not null) await _vm.Session.SaveVersionAsync(); }
    private async void OnSaveAs(object sender, RoutedEventArgs e)
    {
        if (_vm.Session is null) return;
        var folder = await WindowHelper.PickFolderAsync(this, "Zielordner für Kopie wählen");
        if (folder is null) return;
        var dest = Path.Combine(folder, Path.GetFileName(_vm.Session.Book.DirectoryPath));
        var n = 2;
        while (Directory.Exists(dest))
            dest = Path.Combine(folder, $"{_vm.Session.Book.Manifest.Title} Kopie {n++}{Book.FileExtension}");
        var keep = _vm.Session.RemoteUrl is not null &&
                   await WindowHelper.ConfirmAsync(RootGrid.XamlRoot, "Server-Verbindung übernehmen?", "Soll die Kopie mit demselben Server verbunden bleiben?", "Ja, behalten", "Nein, ohne Server");
        await _vm.SaveAsAsync(dest, keep);
    }
    private async void OnExport(object sender, RoutedEventArgs e) => await ShowExportDialogAsync();
    private void OnOpenInExplorer(object sender, RoutedEventArgs e) { if (_vm.Session is not null) WindowHelper.OpenInExplorer(_vm.Session.Book.DirectoryPath); }
    private async void OnCloseBook(object sender, RoutedEventArgs e) => await _vm.CloseBookAsync();
    private void OnOpenSettings(object sender, RoutedEventArgs e) => OpenSettingsWindow();
    private void OnExit(object sender, RoutedEventArgs e) => Close();

    private void OnFind(object sender, RoutedEventArgs e) => Workspace.OpenFind(replaceMode: false);
    private void OnReplace(object sender, RoutedEventArgs e) => Workspace.OpenFind(replaceMode: true);
    private async void OnFindNext(object sender, RoutedEventArgs e) => await Workspace.StepFindAsync(forward: true);
    private async void OnFindPrev(object sender, RoutedEventArgs e) => await Workspace.StepFindAsync(forward: false);
    private void OnOpenSpelling(object sender, RoutedEventArgs e) => OpenSpellingWindow();
    private async void OnAlignQuotes(object sender, RoutedEventArgs e)
    {
        if (_vm.Session is null) return;
        var style = _vm.Session.Book.Manifest.EffectiveQuoteStyle;
        var texts = _vm.Session.Book.Manifest.TextIds.Select(id => { try { return _vm.Session.Book.ReadScene(id).Body; } catch { return ""; } }).ToList();
        var conv = QuoteConversion.TryCreate(style, texts);
        if (conv is null)
        {
            await WindowHelper.ShowMessageAsync(RootGrid.XamlRoot, "Anführungszeichen", QuoteConversion.NothingToDo(style));
            return;
        }
        if (await WindowHelper.ConfirmAsync(RootGrid.XamlRoot, conv.Question, conv.Explanation, "Angleichen", conv.Declining))
            await _vm.Session.ConvertAllQuotesAsync(conv.Style);
    }

    private async void OnFormat(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string kind)
            await Workspace.FormatAsync(kind);
    }

    private void OnOpenWiki(object sender, RoutedEventArgs e) => OpenWikiWindow(null);
    private void OnOpenTimeline(object sender, RoutedEventArgs e) => OpenTimelineWindow();
    private void OnOpenStats(object sender, RoutedEventArgs e) => OpenStatsWindow();
    private async void OnNewFeedback(object sender, RoutedEventArgs e) => await ShowNewFeedbackDialogAsync();
    private async void OnImportWord(object sender, RoutedEventArgs e) => await ShowImportWordDialogAsync();
    private async void OnOpenBackups(object sender, RoutedEventArgs e) => await ShowBackupDialogAsync();
    private async void OnOpenServer(object sender, RoutedEventArgs e) => await ShowServerDialogAsync();
    private async void OnExportProof(object sender, RoutedEventArgs e) => await ExportProofFlowAsync(null);

    private void OnOpenHistoryGraph(object sender, RoutedEventArgs e) => OpenHistoryGraphWindow();
    private async void OnStartExperiment(object sender, RoutedEventArgs e) => await ShowStartExperimentDialogAsync();
    private async void OnSetMilestone(object sender, RoutedEventArgs e) => await ShowMilestoneDialogAsync();
    private async void OnSyncNow(object sender, RoutedEventArgs e) { if (_vm.Session is not null) await _vm.Session.SyncAsync(integrate: true, silent: false); }

    private void OnToggleNavigator(object sender, RoutedEventArgs e) => Workspace.ToggleNavigator();
    private void OnToggleInspector(object sender, RoutedEventArgs e) => Workspace.ToggleInspector();
    private async void OnToggleComments(object sender, RoutedEventArgs e) => await Workspace.ToggleCommentsAsync();
    private async void OnToggleFocus(object sender, RoutedEventArgs e) => await Workspace.SetFocusModeAsync(!_vm.Settings.FocusMode);

    private void OnOpenHelp(object sender, RoutedEventArgs e) => OpenHelpWindow();
    private async void OnOpenTour(object sender, RoutedEventArgs e) => await ShowWelcomeTourAsync();
    private async void OnSampleBook(object sender, RoutedEventArgs e) => await _vm.CreateAndOpenSampleBookAsync();
    private async void OnProblemReport(object sender, RoutedEventArgs e)
    {
        var dlg = new ProblemReportDialog(_vm.Diagnostics, _vm.Session);
        await WindowHelper.ShowDialogAsync(RootGrid.XamlRoot, dlg);
    }
    private async void OnAbout(object sender, RoutedEventArgs e)
    {
        var dlg = new AboutDialog();
        await WindowHelper.ShowDialogAsync(RootGrid.XamlRoot, dlg);
    }
}
