using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Zadur.App.Services;
using Zadur.App.ViewModels;
using Zadur.Core.Model;

namespace Zadur.App.Views;

public sealed partial class BookWorkspaceView : UserControl
{
    private BookSession? _session;
    private string? _toastCommitHash;
    private CancellationTokenSource? _toastCts;
    private bool _toastPinned;
    private bool _showNavigator = true;
    private bool _showInspector = true;

    public event Action? StartExperimentRequested;
    public event Action<string?>? AdoptExperimentRequested;
    public event Action? SetMilestoneRequested;
    public event Action? OpenWikiRequested;
    public event Action<string>? OpenWikiEntryRequested;
    public event Action<string, WikiKind>? CreateWikiEntryRequested;
    public event Action? OpenHistoryGraphRequested;
    public event Action? OpenExportRequested;
    public event Action? OpenServerRequested;
    public event Action? OpenBackupsRequested;
    public event Action<string?>? ExportProofRequested;
    public event Action? NewFeedbackRequested;
    public event Action? ImportWordRequested;
    public event Action? OpenConflictsRequested;
    public event Action<bool>? FocusModeChanged;

    public BookWorkspaceView()
    {
        InitializeComponent();

        Navigator.TargetSelected += target => Inspector.SetTarget(target);
        Inspector.OpenBackupsRequested += () => OpenBackupsRequested?.Invoke();
        Inspector.OpenServerRequested += () => OpenServerRequested?.Invoke();
        Inspector.ExportProofRequested += commit => ExportProofRequested?.Invoke(commit);
        Inspector.NewFeedbackRequested += () => NewFeedbackRequested?.Invoke();
        Inspector.ImportWordRequested += () => ImportWordRequested?.Invoke();
        Inspector.OpenHistoryGraphRequested += () => OpenHistoryGraphRequested?.Invoke();
        Inspector.OpenWikiEntryRequested += id => OpenWikiEntryRequested?.Invoke(id);

        EditorView.EscapePressed += OnEscapePressed;
        EditorView.CreateWikiEntryRequested += (name, kind) => CreateWikiEntryRequested?.Invoke(name, kind);
    }

    public void BindSession(BookSession? session)
    {
        if (_session is not null)
            DetachSessionEvents(_session);

        _session = session;
        Navigator.BindSession(session);
        Inspector.BindSession(session);
        FindBar.BindSession(session);
        EditorView.BindSession(session);

        if (session is not null)
        {
            AttachSessionEvents(session);
            var settings = AppViewModel.Shared.Settings;
            CommentsToggle.IsChecked = settings.ShowComments;
            FocusToggle.IsChecked = settings.FocusMode;
            ApplyFocusModeLayout(settings.FocusMode);
            RefreshChrome();
        }
    }

    private void AttachSessionEvents(BookSession s)
    {
        s.PropertyChanged += OnSessionPropertyChanged;
        s.StructureChanged += OnStructureChanged;
        s.HistoryChanged += OnHistoryChanged;
        s.NotesChanged += OnNotesChanged;
        s.FeedbackChanged += OnFeedbackChanged;
        s.ToastChanged += OnToastChanged;
        s.OpenWikiEntryRequested += OnOpenWikiEntryRequested;
    }

    private void DetachSessionEvents(BookSession s)
    {
        s.PropertyChanged -= OnSessionPropertyChanged;
        s.StructureChanged -= OnStructureChanged;
        s.HistoryChanged -= OnHistoryChanged;
        s.NotesChanged -= OnNotesChanged;
        s.FeedbackChanged -= OnFeedbackChanged;
        s.ToastChanged -= OnToastChanged;
        s.OpenWikiEntryRequested -= OnOpenWikiEntryRequested;
    }

    private void OnSessionPropertyChanged(object? sender, PropertyChangedEventArgs e) =>
        RunOnUi(RefreshChrome);

    private void OnStructureChanged() => RunOnUi(() =>
    {
        Navigator.Rebuild();
        Inspector.RebuildDetails();
        RefreshStatusBar();
    });

    private void OnHistoryChanged() => RunOnUi(() => Inspector.RebuildHistory());
    private void OnNotesChanged() => RunOnUi(() => Inspector.RebuildNotes());
    private void OnFeedbackChanged() => RunOnUi(() => Inspector.RebuildFeedback());
    private void OnToastChanged(ToastNotice? notice) => RunOnUi(() => ShowToast(notice));
    private void OnOpenWikiEntryRequested(string id) => RunOnUi(() => OpenWikiEntryRequested?.Invoke(id));

    private void RunOnUi(Action action)
    {
        if (DispatcherQueue.HasThreadAccess) action();
        else DispatcherQueue.TryEnqueue(() => action());
    }

    public void RefreshChrome()
    {
        if (_session is null) return;

        // Branch pill
        BranchLabel.Text = _session.BranchName;
        BranchDot.Fill = (Brush)Application.Current.Resources[_session.IsOnExperiment ? "ZadurExperimentBrush" : "ZadurAccentBrush"];
        DirtyDot.Visibility = _session.HasChangesSinceVersion ? Visibility.Visible : Visibility.Collapsed;

        // Format states
        ItalicToggle.IsChecked = _session.FormatState.Italic;
        BoldToggle.IsChecked = _session.FormatState.Bold;
        QuoteToggle.IsChecked = _session.FormatState.Quote;

        // Server Sync button
        if (_session.RemoteUrl is null)
        {
            SyncButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            SyncButton.Visibility = Visibility.Visible;
            SyncButton.IsEnabled = _session.ServerState != ServerSyncState.Syncing;
            SyncLabel.Text = _session.ServerState switch
            {
                ServerSyncState.Syncing => "Gleiche ab …",
                ServerSyncState.ServerHasNew => "Neu auf Server",
                ServerSyncState.NeedsMerge => "Konflikt klären",
                ServerSyncState.Offline => "Offline",
                ServerSyncState.Untrusted => "Server prüfen",
                _ => "Abgleichen"
            };
        }

        // Find bar
        FindBar.Visibility = _session.IsFindOpen ? Visibility.Visible : Visibility.Collapsed;
        if (_session.IsFindOpen) FindBar.RefreshState();

        // Comparison overlay
        if (_session.ComparingVersion is not null && _session.ComparingOldText is not null)
        {
            ComparisonView.Show(_session, _session.ComparingVersion, _session.ComparingOldText, _session.ComparingCurrentText ?? "");
            ComparisonView.Visibility = Visibility.Visible;
        }
        else
        {
            ComparisonView.Visibility = Visibility.Collapsed;
        }

        RebuildBanners();
        RefreshStatusBar();
    }

    private void RefreshStatusBar()
    {
        if (_session is null) return;
        SceneCountStatus.Text = $"Szene: {_session.SceneWords:N0} Wörter · {_session.SceneCharacters:N0} Zeichen";
        var goal = _session.Book.Manifest.Goal;
        BookCountStatus.Text = goal is > 0
            ? $"Buch: {_session.TotalBookWords:N0} / {goal.Value:N0} Wörter"
            : $"Buch: {_session.TotalBookWords:N0} Wörter";

        var dailyGoal = AppViewModel.Shared.Settings.DailyWordGoal;
        TodayCountStatus.Text = dailyGoal > 0
            ? $"Heute: {_session.TodayWords:N0} / {dailyGoal:N0}"
            : $"Heute: {_session.TodayWords:N0}";

        if (_session.IsWritingPending)
            SaveStateStatus.Text = "Speichert …";
        else if (_session.HasChangesSinceVersion)
            SaveStateStatus.Text = "Auf Festplatte gesichert · Neue Version offen (Strg+S)";
        else if (_session.LastVersionDate is { } dt)
            SaveStateStatus.Text = $"Gesichert um {dt.ToLocalTime():HH:mm}";
        else
            SaveStateStatus.Text = "Gesichert";
    }

    private void RebuildBanners()
    {
        BannersPanel.Children.Clear();
        if (_session is null) return;

        // 1. Adoption / Conflict in progress
        if (_session.Adoption is { } adoption)
        {
            var bar = new InfoBar
            {
                IsOpen = true,
                IsClosable = false,
                Severity = InfoBarSeverity.Warning,
                Title = $"Übernahme läuft: {adoption.Name}",
                Message = "Einige Textstellen erfordern deine Entscheidung. Solange ist der Editor schreibgeschützt."
            };
            var btn = new Button { Content = "Konflikte klären …" };
            btn.Click += (_, _) => OpenConflictsRequested?.Invoke();
            bar.ActionButton = btn;
            BannersPanel.Children.Add(bar);
        }

        // 2. Server diverged / Needs merge
        if (_session.ServerState == ServerSyncState.NeedsMerge && _session.Adoption is null)
        {
            var bar = new InfoBar
            {
                IsOpen = true,
                IsClosable = false,
                Severity = InfoBarSeverity.Warning,
                Title = "Auf Server und diesem PC wurde gleichzeitig geschrieben",
                Message = "Die Fassungen müssen zusammengeführt werden."
            };
            var btn = new Button { Content = "Zusammenführen …" };
            btn.Click += async (_, _) => await StartServerMergeAsync();
            bar.ActionButton = btn;
            BannersPanel.Children.Add(bar);
        }

        // 3. Untrusted server
        if (_session.UntrustedServerUrl is { } untrusted)
        {
            var bar = new InfoBar
            {
                IsOpen = true,
                IsClosable = false,
                Severity = InfoBarSeverity.Warning,
                Title = "Unbekannter Server in diesem Buch",
                Message = $"Dieses Buch verweist auf „{untrusted}“. Erst nach deiner Bestätigung verbindet sich Zadur dorthin."
            };
            var btn = new Button { Content = "Diesem Server vertrauen" };
            btn.Click += async (_, _) =>
            {
                await _session.Book.TrustServerAsync();
                await _session.RefreshMetadataAsync();
            };
            bar.ActionButton = btn;
            BannersPanel.Children.Add(bar);
        }

        // 4. Cloud-synced folder warning (OneDrive, Dropbox, Nextcloud, Syncthing, ...)
        if (_session.SyncFinding is { } sync)
        {
            var bar = new InfoBar
            {
                IsOpen = true,
                Severity = InfoBarSeverity.Warning,
                Title = $"Dieses Buch liegt in einem synchronisierten Ordner ({sync.Service})",
                Message = "Cloud-Dienste können den Verlauf beschädigen. Verschiebe das Buch besser in einen lokalen Ordner und nutze Zadurs Server-Abgleich."
            };
            var btn = new Button { Content = "In lokalen Ordner verschieben …" };
            btn.Click += async (_, _) =>
            {
                if (App.MainWindowInstance is null) return;
                var folder = await WindowHelper.PickFolderAsync(App.MainWindowInstance, "Hierher verschieben");
                if (folder is not null)
                    await AppViewModel.Shared.MoveOpenBookAsync(folder);
            };
            bar.ActionButton = btn;
            bar.Closed += (_, _) => _session.DismissSyncBanner(remember: true);
            BannersPanel.Children.Add(bar);
        }

        // 5. Legacy .stet extension offer
        if (_session.OffersNewExtension)
        {
            var bar = new InfoBar
            {
                IsOpen = true,
                Severity = InfoBarSeverity.Informational,
                Title = "Dieses Buch nutzt noch die ältere Endung .stet",
                Message = "Zadur verwendet heute .crea. Der Inhalt ist identisch – du kannst den Ordner direkt umbenennen."
            };
            var btn = new Button { Content = "In .crea umbenennen" };
            btn.Click += async (_, _) => await AppViewModel.Shared.RenameStetToCreaAsync();
            bar.ActionButton = btn;
            bar.Closed += (_, _) => _session.DismissStetBanner(remember: true);
            BannersPanel.Children.Add(bar);
        }

        // 6. Removed dangerous git settings
        if (_session.RemovedGitSettings.Count > 0)
        {
            var bar = new InfoBar
            {
                IsOpen = true,
                Severity = InfoBarSeverity.Warning,
                Title = "Unsichere Einstellungen im Buch wurden entfernt",
                Message = $"Aus .git/config entfernt (Sicherung in config.entfernt): {string.Join(", ", _session.RemovedGitSettings)}"
            };
            bar.Closed += (_, _) => _session.DismissRemovedSettingsBanner();
            BannersPanel.Children.Add(bar);
        }

        // 7. Health check warning
        if (_session.HealthWarning is { } hw)
        {
            var msg = hw.ConflictCopies.Count > 0
                ? $"Es wurden {hw.ConflictCopies.Count} Konfliktkopie(n) gefunden ({string.Join(", ", hw.ConflictCopies.Take(3))})."
                : hw.IntegrityProblem ?? "Prüfung ergab einen Hinweis.";
            var bar = new InfoBar
            {
                IsOpen = true,
                Severity = InfoBarSeverity.Error,
                Title = "Hinweis zur Buch-Integrität",
                Message = msg
            };
            bar.Closed += (_, _) => _session.DismissHealthBanner();
            BannersPanel.Children.Add(bar);
        }

        // 8. Signing problem
        if (!string.IsNullOrEmpty(_session.SigningProblem))
        {
            var bar = new InfoBar
            {
                IsOpen = true,
                Severity = InfoBarSeverity.Warning,
                Title = "Version wurde ohne Signatur gesichert",
                Message = _session.SigningProblem
            };
            bar.Closed += (_, _) => _session.DismissSigningBanner();
            BannersPanel.Children.Add(bar);
        }

        // 9. Backup warning
        if (!string.IsNullOrEmpty(_session.BackupWarning))
        {
            var bar = new InfoBar
            {
                IsOpen = true,
                Severity = InfoBarSeverity.Warning,
                Title = "Automatisches Backup nicht möglich",
                Message = _session.BackupWarning
            };
            var btn = new Button { Content = "Backups …" };
            btn.Click += (_, _) => OpenBackupsRequested?.Invoke();
            bar.ActionButton = btn;
            BannersPanel.Children.Add(bar);
        }
    }

    private async Task StartServerMergeAsync()
    {
        if (_session is null) return;
        try
        {
            var res = await _session.Book.MergeWithServerAsync();
            await _session.RefreshMetadataAsync();
            if (res is Core.Books.AdoptionResult.Conflicts)
                OpenConflictsRequested?.Invoke();
            else
                await _session.SyncAsync(integrate: true, silent: false);
        }
        catch (Exception ex)
        {
            _session.RaiseError(ex.Message);
        }
    }

    // -------------------------------------------------------------------------
    // Public commands invoked from MainWindow menus & shortcuts

    public void OpenFind(bool replaceMode)
    {
        if (_session is null) return;
        _ = OpenFindAsync(replaceMode);
    }

    private async Task OpenFindAsync(bool replaceMode)
    {
        if (_session is null) return;
        var sel = EditorView.IsReady ? (await EditorView.SelectedTextAsync()).Trim() : "";
        var seed = sel.Length > 0 && sel.Length <= 80 && !sel.Contains('\n') ? sel : null;
        _session.OpenFind(replaceMode, seed);
        FindBar.Visibility = Visibility.Visible;
        FindBar.FocusInput(replaceMode, seed);
    }

    public async Task StepFindAsync(bool forward)
    {
        if (_session is null) return;
        if (!_session.IsFindOpen)
        {
            OpenFind(replaceMode: false);
            return;
        }
        await _session.StepFindAsync(forward);
        FindBar.RefreshState();
    }

    public async Task FormatAsync(string kind)
    {
        if (EditorView.IsReady)
            await EditorView.FormatAsync(kind);
    }

    public void ToggleNavigator()
    {
        _showNavigator = !_showNavigator;
        NavigatorToggle.IsChecked = _showNavigator;
        NavigatorColumn.Width = _showNavigator ? new GridLength(252) : new GridLength(0);
    }

    public void ToggleInspector(int? selectTab = null)
    {
        if (selectTab.HasValue)
        {
            _showInspector = true;
            Inspector.SelectTab(selectTab.Value);
        }
        else
        {
            _showInspector = !_showInspector;
        }
        InspectorToggle.IsChecked = _showInspector;
        InspectorColumn.Width = _showInspector ? new GridLength(320) : new GridLength(0);
    }

    public async Task ToggleCommentsAsync()
    {
        var s = AppViewModel.Shared.Settings;
        s.ShowComments = !s.ShowComments;
        s.Save();
        CommentsToggle.IsChecked = s.ShowComments;
        if (_session is not null && EditorView.IsReady)
            await EditorView.ApplySettingsAsync(s, _session.Book.Manifest);
    }

    public async Task SetFocusModeAsync(bool enabled)
    {
        var s = AppViewModel.Shared.Settings;
        s.FocusMode = enabled;
        s.Save();
        FocusToggle.IsChecked = enabled;
        ApplyFocusModeLayout(enabled);
        FocusModeChanged?.Invoke(enabled);
        if (_session is not null && EditorView.IsReady)
            await EditorView.ApplySettingsAsync(s, _session.Book.Manifest);
    }

    private void ApplyFocusModeLayout(bool focus)
    {
        ToolbarBorder.Visibility = focus ? Visibility.Collapsed : Visibility.Visible;
        StatusBarBorder.Visibility = focus ? Visibility.Collapsed : Visibility.Visible;
        ExitFocusPill.Visibility = focus ? Visibility.Visible : Visibility.Collapsed;
        NavigatorColumn.Width = focus || !_showNavigator ? new GridLength(0) : new GridLength(252);
        InspectorColumn.Width = focus || !_showInspector ? new GridLength(0) : new GridLength(320);
    }

    public async Task ApplyEditorSettingsAsync()
    {
        if (_session is not null && EditorView.IsReady)
            await EditorView.ApplySettingsAsync(AppViewModel.Shared.Settings, _session.Book.Manifest);
    }

    // -------------------------------------------------------------------------
    // Floating Save Toast

    private void ShowToast(ToastNotice? notice)
    {
        _toastCts?.Cancel();
        _toastPinned = false;

        if (notice is null)
        {
            ToastBorder.Visibility = Visibility.Collapsed;
            return;
        }

        _toastCommitHash = notice.CommitHash;
        ToastMessage.Text = notice.Message;
        ToastNoteBox.Text = string.Empty;
        ToastNoteRow.Visibility = !string.IsNullOrEmpty(notice.CommitHash) ? Visibility.Visible : Visibility.Collapsed;
        ToastBorder.Visibility = Visibility.Visible;

        _toastCts = new CancellationTokenSource();
        var ct = _toastCts.Token;
        var duration = string.IsNullOrEmpty(notice.CommitHash) ? 4500 : 7500;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(duration, ct);
                RunOnUi(() =>
                {
                    if (!_toastPinned)
                        ToastBorder.Visibility = Visibility.Collapsed;
                });
            }
            catch (OperationCanceledException) { }
        }, ct);
    }

    private void OnToastNoteFocus(object sender, RoutedEventArgs e) => _toastPinned = true;

    private async void OnToastNoteKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            await SaveToastNoteAsync();
        }
        else if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            ToastBorder.Visibility = Visibility.Collapsed;
        }
    }

    private async void OnSaveToastNoteClick(object sender, RoutedEventArgs e) => await SaveToastNoteAsync();

    private async Task SaveToastNoteAsync()
    {
        if (_session is null || string.IsNullOrEmpty(_toastCommitHash)) return;
        var text = ToastNoteBox.Text.Trim();
        ToastBorder.Visibility = Visibility.Collapsed;
        if (!string.IsNullOrEmpty(text))
            await _session.AddNoteToVersionAsync(_toastCommitHash, text);
    }

    private void OnCloseToastClick(object sender, RoutedEventArgs e) =>
        ToastBorder.Visibility = Visibility.Collapsed;

    // -------------------------------------------------------------------------
    // Branch & Experiment flyout

    private async void OnBranchFlyoutOpening(object? sender, object e)
    {
        BranchFlyout.Items.Clear();
        if (_session is null) return;

        var mainBranch = await _session.Book.MainBranchAsync();
        var mainItem = new ToggleMenuFlyoutItem
        {
            Text = "Hauptfassung",
            IsChecked = !_session.IsOnExperiment
        };
        mainItem.Click += async (_, _) => await SwitchBranchAsync(mainBranch);
        BranchFlyout.Items.Add(mainItem);

        var activeExps = _session.Experiments.Where(x => !x.IsShelved).ToList();
        var shelvedExps = _session.Experiments.Where(x => x.IsShelved).ToList();

        if (activeExps.Count > 0)
        {
            BranchFlyout.Items.Add(new MenuFlyoutSeparator());
            foreach (var exp in activeExps)
            {
                var b = exp.Branch;
                var item = new ToggleMenuFlyoutItem
                {
                    Text = $"Experiment: {exp.Name}",
                    IsChecked = _session.CurrentBranch == b
                };
                item.Click += async (_, _) => await SwitchBranchAsync(b);
                BranchFlyout.Items.Add(item);
            }
        }

        BranchFlyout.Items.Add(new MenuFlyoutSeparator());

        var newExp = new MenuFlyoutItem { Text = "Neues Experiment starten …" };
        newExp.Click += (_, _) => StartExperimentRequested?.Invoke();
        BranchFlyout.Items.Add(newExp);

        if (_session.IsOnExperiment)
        {
            var curBranch = _session.CurrentBranch;
            var adoptItem = new MenuFlyoutItem { Text = "In Hauptfassung übernehmen …" };
            adoptItem.Click += (_, _) => AdoptExperimentRequested?.Invoke(curBranch);
            BranchFlyout.Items.Add(adoptItem);

            var shelveItem = new MenuFlyoutItem { Text = "Experiment ablegen" };
            shelveItem.Click += async (_, _) =>
            {
                try
                {
                    await _session.PersistAsync();
                    await _session.Book.ShelveAsync(curBranch);
                    await _session.RefreshMetadataAsync();
                    if (_session.SelectedSceneId is not null)
                        await _session.SelectSceneAsync(_session.SelectedSceneId);
                    _session.ShowToast("Experiment abgelegt (bleibt im Verlauf erhalten).");
                }
                catch (Exception ex) { _session.RaiseError(ex.Message); }
            };
            BranchFlyout.Items.Add(shelveItem);
        }
        else if (activeExps.Count > 0)
        {
            var adoptSub = new MenuFlyoutSubItem { Text = "Experiment übernehmen" };
            foreach (var exp in activeExps)
            {
                var b = exp.Branch;
                var item = new MenuFlyoutItem { Text = exp.Name };
                item.Click += (_, _) => AdoptExperimentRequested?.Invoke(b);
                adoptSub.Items.Add(item);
            }
            BranchFlyout.Items.Add(adoptSub);
        }

        if (shelvedExps.Count > 0)
        {
            var shelvedSub = new MenuFlyoutSubItem { Text = "Abgelegte Experimente zurückholen" };
            foreach (var exp in shelvedExps)
            {
                var b = exp.Branch;
                var item = new MenuFlyoutItem { Text = exp.Name };
                item.Click += async (_, _) =>
                {
                    try
                    {
                        var restored = await _session.Book.UnshelveAsync(b);
                        await SwitchBranchAsync(restored);
                    }
                    catch (Exception ex) { _session.RaiseError(ex.Message); }
                };
                shelvedSub.Items.Add(item);
            }
            BranchFlyout.Items.Add(shelvedSub);
        }

        BranchFlyout.Items.Add(new MenuFlyoutSeparator());

        var msItem = new MenuFlyoutItem { Text = "Meilenstein setzen …" };
        msItem.Click += (_, _) => SetMilestoneRequested?.Invoke();
        BranchFlyout.Items.Add(msItem);
    }

    private async Task SwitchBranchAsync(string branch)
    {
        if (_session is null || _session.CurrentBranch == branch) return;
        try
        {
            await _session.PersistAsync();
            await _session.Book.SwitchToAsync(branch);
            await _session.RefreshMetadataAsync();
            var targetScene = _session.SelectedSceneId is { } s && _session.Book.Manifest.HasText(s)
                ? s
                : _session.Book.Manifest.SceneIds.FirstOrDefault() ?? _session.Book.Manifest.TextIds.FirstOrDefault();
            if (targetScene is not null)
                await _session.SelectSceneAsync(targetScene);
            if (_session.Editor is { IsReady: true } && _session.CurrentScene is not null)
                await _session.Editor.LoadAsync(_session.CurrentScene.Body);
            _session.ShowToast($"Gewechselt zu: {_session.BranchName}");
        }
        catch (Exception ex)
        {
            _session.RaiseError(ex.Message);
        }
    }

    // -------------------------------------------------------------------------
    // Toolbar event handlers

    private void OnToggleNavigator(object sender, RoutedEventArgs e) => ToggleNavigator();
    private void OnToggleInspector(object sender, RoutedEventArgs e) => ToggleInspector();
    private async void OnSaveVersionClick(object sender, RoutedEventArgs e)
    {
        if (_session is not null)
            await _session.SaveVersionAsync();
    }

    private async void OnFormatClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string kind)
            await FormatAsync(kind);
    }

    private async void OnToggleComments(object sender, RoutedEventArgs e) => await ToggleCommentsAsync();
    private async void OnToggleFocus(object sender, RoutedEventArgs e) => await SetFocusModeAsync(FocusToggle.IsChecked == true);
    private async void OnExitFocusClick(object sender, RoutedEventArgs e) => await SetFocusModeAsync(false);

    private async void OnSyncClick(object sender, RoutedEventArgs e)
    {
        if (_session is null) return;
        if (_session.ServerState == ServerSyncState.NeedsMerge)
            await StartServerMergeAsync();
        else if (_session.ServerState == ServerSyncState.Untrusted)
            OpenServerRequested?.Invoke();
        else
            await _session.SyncAsync(integrate: true, silent: false);
    }

    private void OnOpenWikiClick(object sender, RoutedEventArgs e) => OpenWikiRequested?.Invoke();
    private void OnExportClick(object sender, RoutedEventArgs e) => OpenExportRequested?.Invoke();

    private async void OnEscapePressed()
    {
        if (_session is null) return;
        if (_session.ComparingVersion is not null)
            _session.CloseComparison();
        else if (_session.IsFindOpen)
            await _session.CloseFindAsync();
        else if (AppViewModel.Shared.Settings.FocusMode)
            await SetFocusModeAsync(false);
    }
}
