using System.ComponentModel;
using System.Runtime.CompilerServices;
using Zadur.App.Services;
using Zadur.Core.Books;
using Zadur.Core.Crypto;
using Zadur.Core.Git;
using Zadur.Core.Model;
using Zadur.Core.Platform;
using Zadur.Core.Zip;

namespace Zadur.App.ViewModels;

public enum ServerSyncState
{
    Disconnected,
    Idle,
    Syncing,
    ServerHasNew,
    NeedsMerge,
    Offline,
    Untrusted
}

public sealed record EditorContextMenuRequest(string Text, string? WikiId, int From, int To, double X, double Y);

public sealed record EditorFormatState(bool Italic, bool Bold, bool Quote);

public sealed record ToastNotice(string Message, string? CommitHash = null);

public interface IEditorBridge
{
    bool IsReady { get; }
    Task LoadAsync(string text);
    Task<string> GetTextAsync();
    Task ReplaceTextAsync(string text);
    Task SelectAsync(int from, int to);
    Task RevealAsync(int from, int to);
    Task ReplaceRangeAsync(int from, int to, string text);
    Task ReplaceRangesAsync(IReadOnlyList<TextRange> ranges, string text);
    Task SetSearchMatchesAsync(IReadOnlyList<TextRange> matches, int currentIndex);
    Task FormatAsync(string kind, int? from = null, int? to = null);
    Task InsertCommentAsync(string comment);
    Task SetCommentAuthorAsync(string? author);
    Task SetWikiTermsAsync(IReadOnlyList<WikiEntry> entries);
    Task SetMisspellingsAsync(IReadOnlyList<(TextRange Range, string Word)> misspellings, IReadOnlyList<SpellingHint> hints);
    Task ApplySettingsAsync(AppSettings settings, Manifest manifest);
    Task SetThemeAsync(string theme);
    Task<string> SelectedTextAsync();
    Task FocusAsync();
}

public sealed class BookSession : INotifyPropertyChanged, IDisposable
{
    private readonly AppSettings _settings;
    private readonly DiagnosticsLog _diagnostics;
    private readonly HashSet<string> _ignoredWords = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _persistLock = new(1, 1);

    private CancellationTokenSource? _autosaveCts;
    private CancellationTokenSource? _spellCts;
    private CancellationTokenSource? _findCts;
    private PeriodicTimer? _snapshotTimer;
    private CancellationTokenSource? _snapshotCts;
    private DateTimeOffset? _lastActivityMinute;

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? StructureChanged;
    public event Action? HistoryChanged;
    public event Action? WikiChanged;
    public event Action? NotesChanged;
    public event Action? FeedbackChanged;
    public event Action<ToastNotice?>? ToastChanged;
    public event Action<string>? OpenWikiEntryRequested;
    public event Action<string>? ErrorOccurred;

    public Book Book { get; }
    public LocalBookState LocalState { get; }
    public WindowsSpellChecker SpellChecker { get; }
    public IEditorBridge? Editor { get; set; }

    public string? SelectedSceneId { get; private set; }
    public SceneFile? CurrentScene { get; private set; }

    public string CurrentBranch { get; private set; } = "main";
    public string BranchName { get; private set; } = "Hauptfassung";
    public bool IsOnExperiment => CurrentBranch != _mainBranch;
    private string _mainBranch = "main";

    public bool IsWritingPending { get; private set; }
    public bool HasChangesSinceVersion { get; private set; }
    public DateTimeOffset? LastVersionDate { get; private set; }
    public string? LastVersionCommit { get; private set; }
    public int? LastVersionWords { get; private set; }

    public int SceneWords { get; private set; }
    public int SceneCharacters { get; private set; }
    public int TotalBookWords { get; private set; }
    public int TodayWords { get; private set; }
    public int ActiveMinutes { get; private set; }

    public EditorFormatState FormatState { get; private set; } = new(false, false, false);
    public Dictionary<string, string> SceneTitles { get; private set; } = new(StringComparer.Ordinal);
    public Dictionary<string, int> SceneWordCounts { get; private set; } = new(StringComparer.Ordinal);
    public List<WikiEntry> WikiEntries { get; private set; } = [];
    public List<NoteItem> BookNotes { get; private set; } = [];
    public List<SceneVersion> SceneHistory { get; private set; } = [];
    public Dictionary<string, SignatureInfo> HistorySignatures { get; private set; } = new(StringComparer.Ordinal);
    public Dictionary<string, List<StampRecord>> AllStamps { get; private set; } = new(StringComparer.Ordinal);
    public List<FeedbackEntry> FeedbackEntries { get; private set; } = [];
    public List<Experiment> Experiments { get; private set; } = [];
    public List<Milestone> Milestones { get; private set; } = [];
    public List<SpellingHint> CurrentHints { get; private set; } = [];

    // Banners & Status
    public AdoptionState? Adoption { get; private set; }
    public ServerSyncState ServerState { get; private set; } = ServerSyncState.Disconnected;
    public string? RemoteUrl { get; private set; }
    public string? UntrustedServerUrl { get; private set; }
    public DateTimeOffset? LastSyncTime { get; private set; }
    public string? ServerStatusError { get; private set; }
    public SyncLocationFinding? SyncFinding { get; private set; }
    public string? SigningProblem { get; private set; }
    public bool OffersNewExtension { get; private set; }
    public List<string> RemovedGitSettings { get; private set; } = [];
    public HealthReport? HealthWarning { get; private set; }
    public string? BackupWarning { get; private set; }

    // Reader / OwnBookMark
    public string? ReaderName { get; private set; }
    public bool IsOwnBookMarked => CriticMarkup.OwnBookMark.IsSet(Book.DirectoryPath);
    public string? EffectiveCommentAuthor => IsOwnBookMarked ? null : ReaderName;

    // Comparison overlay
    public SceneVersion? ComparingVersion { get; private set; }
    public string? ComparingOldText { get; private set; }
    public string? ComparingCurrentText { get; private set; }

    // Find & Replace
    public bool IsFindOpen { get; private set; }
    public bool IsReplaceMode { get; private set; }
    public string FindQuery { get; private set; } = string.Empty;
    public BookSearch Search { get; private set; } = new();
    public int? CurrentSearchMatchIndex { get; private set; }

    // Whole-book spelling review
    public SpellingReview SpellingReview { get; private set; } = new();
    public bool IsReviewingSpelling { get; private set; }
    public DateTimeOffset? SpellingReviewedAt { get; private set; }

    private BookSession(Book book, AppSettings settings, DiagnosticsLog diagnostics)
    {
        Book = book;
        _settings = settings;
        _diagnostics = diagnostics;
        LocalState = LocalBookState.Load(book.DirectoryPath);
        SpellChecker = new WindowsSpellChecker(book.Manifest.Language);
    }

    public static async Task<BookSession> OpenAsync(string bookDir, AppSettings settings, DiagnosticsLog diagnostics)
    {
        var removed = new List<string>();
        RepositoryGuard.OnRemoved = (dir, keys) =>
        {
            if (string.Equals(Path.GetFullPath(dir), Path.GetFullPath(bookDir), StringComparison.OrdinalIgnoreCase))
                removed.AddRange(keys);
        };

        var book = new Book(bookDir);
        var startedHistory = await book.StartHistoryIfNeededAsync();
        await book.AdoptCreaNamesAsync();

        var session = new BookSession(book, settings, diagnostics);
        if (removed.Count > 0)
            session.RemovedGitSettings = removed.Distinct(StringComparer.Ordinal).ToList();

        Signing.OnFailure = reason =>
        {
            session.SigningProblem = reason;
            session.Notify(nameof(SigningProblem));
            diagnostics.Record("Signatur fehlgeschlagen: " + reason);
        };

        // Check .stet legacy extension banner
        if (book.DirectoryPath.EndsWith(Book.LegacyFileExtension, StringComparison.OrdinalIgnoreCase) &&
            !session.LocalState.KeepOldExtension)
        {
            session.OffersNewExtension = true;
        }

        // Check synced cloud folder
        if (!session.LocalState.KeepInSyncedFolder)
            session.SyncFinding = SyncLocation.Detect(book.DirectoryPath);

        await session.RefreshMetadataAsync();

        // Pick initial scene
        var initialScene = session.LocalState.LastSceneId is { } last && book.Manifest.HasText(last)
            ? last
            : book.Manifest.SceneIds.FirstOrDefault() ?? book.Manifest.TextIds.FirstOrDefault();

        if (initialScene is not null)
        {
            session.SelectedSceneId = initialScene;
            try { session.CurrentScene = book.ReadScene(initialScene); } catch { /* ignore */ }
        }

        if (startedHistory)
            session.ShowToast("Verlauf für dieses Buch angelegt.");

        session.StartSnapshotLoop();

        // Background tasks: integrity check, auto-sync, auto-backup, pending timestamps
        _ = session.RunOpenBackgroundTasksAsync();

        return session;
    }

    private async Task RunOpenBackgroundTasksAsync()
    {
        try
        {
            var health = await HealthCheck.RunAsync(Book.DirectoryPath, Book.Git);
            if (!health.IsHealthy)
            {
                HealthWarning = health;
                Notify(nameof(HealthWarning));
            }

            if (SelectedSceneId is not null)
                await RefreshSceneHistoryAsync();

            if (RemoteUrl is not null && UntrustedServerUrl is null && Adoption is null)
                await SyncAsync(integrate: true, silent: true);

            await MaybeAutoBackupAsync();
            await ProcessStampsAsync(silent: true);
        }
        catch (Exception ex)
        {
            _diagnostics.Record("Hintergrundaufgabe beim Öffnen: " + ex.Message);
        }
    }

    public async Task RefreshMetadataAsync()
    {
        var mainTask = Book.MainBranchAsync();
        var currentTask = Book.CurrentBranchAsync();
        var adoptionTask = Book.AdoptionInProgressAsync();
        var expTask = Book.ExperimentsAsync();
        var msTask = Book.MilestonesAsync();
        var readerTask = Book.ReaderNameAsync();
        var remoteTask = Book.RemoteUrlAsync();
        var untrustedTask = Book.UntrustedServerAsync();
        var logTask = Book.Git.LogAsync(["HEAD"], limit: 1);
        var changedTask = Book.Git.ChangedPathsAsync();
        var statsTask = Book.WritingStatsAsync();
        var stampsTask = Book.Stamps.AllAsync();

        await Task.WhenAll(mainTask, currentTask, adoptionTask, expTask, msTask, readerTask, remoteTask, untrustedTask, logTask, changedTask, statsTask, stampsTask);

        _mainBranch = mainTask.Result;
        CurrentBranch = currentTask.Result;
        BranchName = await Book.DisplayNameAsync(CurrentBranch);
        Adoption = adoptionTask.Result;
        Experiments = expTask.Result;
        Milestones = msTask.Result;
        WikiEntries = Book.Wiki.Entries();
        FeedbackEntries = Book.Feedback.Entries();
        ReaderName = readerTask.Result;
        RemoteUrl = remoteTask.Result;
        UntrustedServerUrl = untrustedTask.Result;

        if (RemoteUrl is null)
            ServerState = ServerSyncState.Disconnected;
        else if (UntrustedServerUrl is not null)
            ServerState = ServerSyncState.Untrusted;
        else if (ServerState == ServerSyncState.Disconnected)
            ServerState = ServerSyncState.Idle;

        RefreshSceneIndex();
        RefreshNotes();
        RefreshSpellingVocabulary();

        var latestLog = logTask.Result;
        if (latestLog.Count > 0)
        {
            LastVersionCommit = latestLog[0].Hash;
            LastVersionDate = latestLog[0].Date;
            if (latestLog[0].Trailers.TryGetValue("Words", out var wStr) && int.TryParse(wStr, out var w))
                LastVersionWords = w;
        }

        HasChangesSinceVersion = changedTask.Result.Count > 0;
        TodayWords = statsTask.Result.WordsToday(LastVersionWords, TotalBookWords);
        AllStamps = stampsTask.Result;

        if (SelectedSceneId is not null)
            await RefreshSceneHistoryAsync();

        NotifyAll();
        StructureChanged?.Invoke();
        WikiChanged?.Invoke();
        NotesChanged?.Invoke();
        FeedbackChanged?.Invoke();
        HistoryChanged?.Invoke();
    }

    public void RefreshSceneIndex()
    {
        var titles = new Dictionary<string, string>(StringComparer.Ordinal);
        var words = new Dictionary<string, int>(StringComparer.Ordinal);
        var storyTotal = 0;
        var storySet = Book.Manifest.SceneIds.ToHashSet(StringComparer.Ordinal);

        foreach (var id in Book.Manifest.TextIds.Concat(Book.UnplacedSceneIds()))
        {
            try
            {
                var sc = Book.ReadScene(id);
                titles[id] = sc.DisplayTitle;
                var w = TextStats.Words(sc.Body);
                words[id] = w;
                if (storySet.Contains(id)) storyTotal += w;
            }
            catch
            {
                titles[id] = id;
                words[id] = 0;
            }
        }

        SceneTitles = titles;
        SceneWordCounts = words;
        TotalBookWords = storyTotal;
        Notify(nameof(TotalBookWords));
    }

    public void RefreshNotes()
    {
        BookNotes = Book.Notes();
        NotesChanged?.Invoke();
    }

    public void RefreshFeedback()
    {
        FeedbackEntries = Book.Feedback.Entries();
        FeedbackChanged?.Invoke();
    }

    public async Task RefreshSceneHistoryAsync()
    {
        if (SelectedSceneId is null)
        {
            SceneHistory = [];
            HistoryChanged?.Invoke();
            return;
        }

        SceneHistory = await Book.HistoryOfSceneAsync(SelectedSceneId, _settings.DeviceId);
        var versionCommits = SceneHistory.Where(v => !v.IsSnapshot).Select(v => v.Commit.Hash).Distinct().ToList();
        HistorySignatures = await Book.SignaturesOfAsync(versionCommits);
        AllStamps = await Book.Stamps.AllAsync();
        HistoryChanged?.Invoke();
    }

    public async Task AttachEditorAsync(IEditorBridge editor)
    {
        Editor = editor;
        await editor.ApplySettingsAsync(_settings, Book.Manifest);
        await editor.SetThemeAsync(_settings.Theme);
        await editor.SetCommentAuthorAsync(EffectiveCommentAuthor);
        await editor.SetWikiTermsAsync(WikiEntries);
        if (SelectedSceneId is not null)
            await LoadSceneIntoEditorAsync(SelectedSceneId);
    }

    public async Task SelectSceneAsync(string sceneId)
    {
        if (SelectedSceneId == sceneId && CurrentScene is not null)
            return;

        await PersistAsync();
        CloseComparison();

        SelectedSceneId = sceneId;
        LocalState.LastSceneId = sceneId;
        LocalState.Save(Book.DirectoryPath);

        await LoadSceneIntoEditorAsync(sceneId);
        await RefreshSceneHistoryAsync();
        Notify(nameof(SelectedSceneId));
        Notify(nameof(CurrentScene));
    }

    private async Task LoadSceneIntoEditorAsync(string sceneId)
    {
        try
        {
            CurrentScene = Book.ReadScene(sceneId);
        }
        catch (Exception ex)
        {
            RaiseError(ex.Message);
            return;
        }

        if (Editor is { IsReady: true })
        {
            await Editor.LoadAsync(CurrentScene.Body);
            await CheckSpellingNowAsync();
            if (IsFindOpen && !string.IsNullOrEmpty(FindQuery))
                await HighlightCurrentSceneSearchMatchesAsync();
        }
    }

    public void OnEditorChanged()
    {
        if (Adoption is not null) return;
        IsWritingPending = true;
        HasChangesSinceVersion = true;
        Notify(nameof(IsWritingPending));
        Notify(nameof(HasChangesSinceVersion));

        ScheduleAutosave();
        ScheduleSpellCheck(700);
        if (IsFindOpen && !string.IsNullOrEmpty(FindQuery))
            ScheduleFindRefresh();
    }

    public void OnEditorStats(int words, int characters)
    {
        SceneWords = words;
        SceneCharacters = characters;
        if (SelectedSceneId is not null)
        {
            var old = SceneWordCounts.GetValueOrDefault(SelectedSceneId);
            SceneWordCounts[SelectedSceneId] = words;
            if (Book.Manifest.SceneIds.Contains(SelectedSceneId))
            {
                TotalBookWords += words - old;
                TodayWords += words - old;
            }
        }
        Notify(nameof(SceneWords));
        Notify(nameof(SceneCharacters));
        Notify(nameof(TotalBookWords));
        Notify(nameof(TodayWords));
    }

    public void OnEditorActivity()
    {
        var now = DateTimeOffset.UtcNow;
        if (_lastActivityMinute is null || (now - _lastActivityMinute.Value).TotalSeconds >= 60)
        {
            _lastActivityMinute = now;
            ActiveMinutes++;
        }
    }

    public void OnEditorFormatChanged(EditorFormatState state)
    {
        FormatState = state;
        Notify(nameof(FormatState));
    }

    public void OnEditorOpenWiki(string wikiId) => OpenWikiEntryRequested?.Invoke(wikiId);

    private void ScheduleAutosave()
    {
        _autosaveCts?.Cancel();
        _autosaveCts = new CancellationTokenSource();
        var token = _autosaveCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(1500, token);
                await PersistAsync();
            }
            catch (OperationCanceledException) { }
        }, token);
    }

    public async Task PersistAsync()
    {
        if (Adoption is not null) return;
        await _persistLock.WaitAsync();
        try
        {
            if (SelectedSceneId is null || CurrentScene is null || Editor is not { IsReady: true })
                return;

            var text = await Editor.GetTextAsync();
            CurrentScene.Body = YamlHelpers.NormalizeLf(text);
            Book.WriteScene(CurrentScene);
            SceneTitles[SelectedSceneId] = CurrentScene.DisplayTitle;
            IsWritingPending = false;
            Notify(nameof(IsWritingPending));
            RefreshNotes();
        }
        catch (Exception ex)
        {
            _diagnostics.Record("Automatisches Speichern: " + ex.Message);
        }
        finally
        {
            _persistLock.Release();
        }
    }

    public async Task<SaveResult?> SaveVersionAsync(string? customSubject = null)
    {
        if (Adoption is not null)
        {
            RaiseError("Während einer offenen Übernahme kann keine neue Version gesichert werden.");
            return null;
        }

        await PersistAsync();

        // Register SSH signer key into signers/ on first signed save
        if (Signing.Current is { } setup)
            Book.RegisterSigner(setup);

        var minutes = ActiveMinutes;
        var res = await Book.SaveVersionAsync(activeMinutes: minutes > 0 ? minutes : null, customSubject: customSubject);
        if (res is null)
        {
            ShowToast("Keine Änderungen seit der letzten Version.");
            return null;
        }

        ActiveMinutes = 0;
        HasChangesSinceVersion = false;
        LastVersionCommit = res.Commit;
        LastVersionDate = DateTimeOffset.Now;
        LastVersionWords = Book.TotalWords();
        Notify(nameof(HasChangesSinceVersion));
        Notify(nameof(LastVersionDate));

        await RefreshSceneHistoryAsync();
        ShowToast(res.Subject, res.Commit);

        // Background: daily timestamp + non-integrating push + auto-backup
        _ = Task.Run(async () =>
        {
            try
            {
                if (_settings.TimestampsEnabled && _settings.TimestampAuthorities.Count > 0)
                {
                    await Book.Stamps.QueueVersionAsync(res.Commit, daily: true);
                    await ProcessStampsAsync(silent: true);
                }
                if (RemoteUrl is not null && UntrustedServerUrl is null)
                    await SyncAsync(integrate: false, silent: true);
                await MaybeAutoBackupAsync();
            }
            catch (Exception ex)
            {
                _diagnostics.Record("Nach dem Sichern: " + ex.Message);
            }
        });

        return res;
    }

    public async Task AddNoteToVersionAsync(string commitHash, string noteText)
    {
        var trimmed = noteText.Trim();
        if (string.IsNullOrEmpty(trimmed)) return;
        await Book.Git.AddNoteAsync(trimmed, commitHash);
        await RefreshSceneHistoryAsync();
        ShowToast("Notiz zur Version gespeichert.");
    }

    public async Task TakeSnapshotAsync()
    {
        if (Adoption is not null) return;
        try
        {
            await PersistAsync();
            var snap = await Book.SnapshotAsync(_settings.DeviceId);
            if (snap is not null)
                await RefreshSceneHistoryAsync();
        }
        catch (Exception ex)
        {
            _diagnostics.Record("Schnappschuss: " + ex.Message);
        }
    }

    private void StartSnapshotLoop()
    {
        _snapshotCts = new CancellationTokenSource();
        _snapshotTimer = new PeriodicTimer(TimeSpan.FromMinutes(10));
        var ct = _snapshotCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                while (await _snapshotTimer.WaitForNextTickAsync(ct))
                    await TakeSnapshotAsync();
            }
            catch (OperationCanceledException) { }
        }, ct);
    }

    // -------------------------------------------------------------------------
    // Structure & Scene/Book Metadata mutations

    public void UpdateSceneMetadata(Action<SceneFile> edit)
    {
        if (CurrentScene is null) return;
        edit(CurrentScene);
        Book.WriteScene(CurrentScene);
        SceneTitles[CurrentScene.Id] = CurrentScene.DisplayTitle;
        HasChangesSinceVersion = true;
        Notify(nameof(CurrentScene));
        Notify(nameof(HasChangesSinceVersion));
        StructureChanged?.Invoke();
    }

    public void UpdateManifest(Action<Manifest> edit)
    {
        Book.UpdateManifest(edit);
        HasChangesSinceVersion = true;
        RefreshSceneIndex();
        Notify(nameof(HasChangesSinceVersion));
        StructureChanged?.Invoke();
    }

    public async Task<SceneFile> AddSceneAsync(string chapterId, string? afterSceneId = null)
    {
        await PersistAsync();
        var scene = Book.AddScene(chapterId, afterSceneId);
        RefreshSceneIndex();
        HasChangesSinceVersion = true;
        StructureChanged?.Invoke();
        await SelectSceneAsync(scene.Id);
        return scene;
    }

    public async Task<Chapter> AddChapterAsync(string title, string? afterChapterId = null)
    {
        await PersistAsync();
        var chapter = Book.AddChapter(title, afterChapterId);
        RefreshSceneIndex();
        HasChangesSinceVersion = true;
        StructureChanged?.Invoke();
        await SelectSceneAsync(chapter.SceneIds[0]);
        return chapter;
    }

    public async Task<SceneFile> AddPageAsync(PageKind kind)
    {
        await PersistAsync();
        var scene = Book.AddPage(kind);
        RefreshSceneIndex();
        HasChangesSinceVersion = true;
        StructureChanged?.Invoke();
        await SelectSceneAsync(scene.Id);
        return scene;
    }

    public async Task DeleteSceneAsync(string sceneId)
    {
        await PersistAsync();
        Book.DeleteScene(sceneId);
        RefreshSceneIndex();
        HasChangesSinceVersion = true;
        StructureChanged?.Invoke();
        if (SelectedSceneId == sceneId)
        {
            var next = Book.Manifest.SceneIds.FirstOrDefault() ?? Book.Manifest.TextIds.FirstOrDefault();
            if (next is not null) await SelectSceneAsync(next);
            else { SelectedSceneId = null; CurrentScene = null; }
        }
    }

    // -------------------------------------------------------------------------
    // Comparison Overlay

    public async Task OpenComparisonAsync(SceneVersion version)
    {
        await PersistAsync();
        var oldText = await Book.TextOfAsync(version);
        if (oldText is null)
        {
            RaiseError("Der alte Stand dieser Szene konnte nicht geladen werden.");
            return;
        }
        ComparingVersion = version;
        ComparingOldText = oldText;
        ComparingCurrentText = CurrentScene?.Body ?? string.Empty;
        Notify(nameof(ComparingVersion));
        Notify(nameof(ComparingOldText));
        Notify(nameof(ComparingCurrentText));
    }

    public void CloseComparison()
    {
        ComparingVersion = null;
        ComparingOldText = null;
        ComparingCurrentText = null;
        Notify(nameof(ComparingVersion));
    }

    public async Task RestoreComparedVersionAsync()
    {
        if (ComparingOldText is null || Editor is not { IsReady: true }) return;
        await TakeSnapshotAsync();
        await Editor.ReplaceTextAsync(ComparingOldText);
        CloseComparison();
        ShowToast("Ältere Fassung wiederhergestellt (Strg+Z macht es rückgängig).");
    }

    // -------------------------------------------------------------------------
    // Find & Replace (whole book)

    public void OpenFind(bool replaceMode, string? seedQuery = null)
    {
        IsFindOpen = true;
        IsReplaceMode = replaceMode;
        if (!string.IsNullOrEmpty(seedQuery)) FindQuery = seedQuery;
        Notify(nameof(IsFindOpen));
        Notify(nameof(IsReplaceMode));
        Notify(nameof(FindQuery));
    }

    public async Task CloseFindAsync()
    {
        IsFindOpen = false;
        Search = new BookSearch();
        CurrentSearchMatchIndex = null;
        if (Editor is { IsReady: true })
            await Editor.SetSearchMatchesAsync([], -1);
        Notify(nameof(IsFindOpen));
        Notify(nameof(Search));
    }

    public async Task RunFindAsync(string query, bool replaceMode)
    {
        FindQuery = query;
        IsReplaceMode = replaceMode;
        if (string.IsNullOrEmpty(query))
        {
            Search = new BookSearch();
            CurrentSearchMatchIndex = null;
            if (Editor is { IsReady: true })
                await Editor.SetSearchMatchesAsync([], -1);
            Notify(nameof(Search));
            return;
        }

        var openText = Editor is { IsReady: true } ? await Editor.GetTextAsync() : CurrentScene?.Body ?? string.Empty;
        var scenes = new List<(string, string)>();
        foreach (var id in Book.Manifest.TextIds.Concat(Book.UnplacedSceneIds()))
        {
            if (id == SelectedSceneId)
                scenes.Add((id, openText));
            else
            {
                try { scenes.Add((id, Book.ReadScene(id).Body)); } catch { }
            }
        }

        Search = new BookSearch(query, caseSensitive: replaceMode, scenes);
        CurrentSearchMatchIndex = SelectedSceneId is not null
            ? Search.IndexIn(SelectedSceneId, 0) ?? (Search.Matches.Count > 0 ? 0 : null)
            : (Search.Matches.Count > 0 ? 0 : null);

        await HighlightCurrentSceneSearchMatchesAsync();
        Notify(nameof(Search));
        Notify(nameof(CurrentSearchMatchIndex));
    }

    public async Task StepFindAsync(bool forward)
    {
        if (Search.Matches.Count == 0 || SelectedSceneId is null) return;
        CurrentSearchMatchIndex = Search.IndexAfter(CurrentSearchMatchIndex, SelectedSceneId, forward);
        if (CurrentSearchMatchIndex is null) return;

        var match = Search.Matches[CurrentSearchMatchIndex.Value];
        if (match.SceneId != SelectedSceneId)
            await SelectSceneAsync(match.SceneId);

        await HighlightCurrentSceneSearchMatchesAsync();
        if (Editor is { IsReady: true })
            await Editor.RevealAsync(match.Range.Start, match.Range.End);

        Notify(nameof(CurrentSearchMatchIndex));
    }

    public async Task ReplaceCurrentMatchAsync(string replacement)
    {
        if (CurrentSearchMatchIndex is null || CurrentSearchMatchIndex.Value >= Search.Matches.Count) return;
        var match = Search.Matches[CurrentSearchMatchIndex.Value];
        if (match.SceneId != SelectedSceneId)
            await SelectSceneAsync(match.SceneId);

        if (Editor is { IsReady: true })
        {
            await Editor.ReplaceRangeAsync(match.Range.Start, match.Range.End, replacement);
            await RunFindAsync(FindQuery, replaceMode: true);
            await StepFindAsync(forward: true);
        }
    }

    public async Task ReplaceAllMatchesAsync(string replacement)
    {
        if (string.IsNullOrEmpty(FindQuery) || Search.Matches.Count == 0) return;
        await TakeSnapshotAsync();
        await PersistAsync();

        var totalCount = 0;
        var touchedScenes = 0;
        var sceneIds = Search.Matches.Select(m => m.SceneId).Distinct().ToList();

        foreach (var sid in sceneIds)
        {
            if (sid == SelectedSceneId && Editor is { IsReady: true })
            {
                var text = await Editor.GetTextAsync();
                var ranges = TextSearch.Ranges(FindQuery, text, caseSensitive: true);
                if (ranges.Count > 0)
                {
                    await Editor.ReplaceRangesAsync(ranges, replacement);
                    totalCount += ranges.Count;
                    touchedScenes++;
                }
            }
            else
            {
                var sc = Book.ReadScene(sid);
                var (updated, count) = TextSearch.ReplacingAll(FindQuery, replacement, sc.Body);
                if (count > 0)
                {
                    sc.Body = updated;
                    Book.WriteScene(sc);
                    totalCount += count;
                    touchedScenes++;
                }
            }
        }

        await PersistAsync();
        await RunFindAsync(FindQuery, replaceMode: true);
        ShowToast(BookSearch.Replaced(totalCount, touchedScenes));
    }

    private async Task HighlightCurrentSceneSearchMatchesAsync()
    {
        if (Editor is not { IsReady: true } || SelectedSceneId is null) return;
        var indices = Search.IndicesIn(SelectedSceneId);
        var ranges = indices.Select(i => Search.Matches[i].Range).ToList();
        var localCurrent = CurrentSearchMatchIndex is not null ? indices.IndexOf(CurrentSearchMatchIndex.Value) : -1;
        await Editor.SetSearchMatchesAsync(ranges, localCurrent);
    }

    private void ScheduleFindRefresh()
    {
        _findCts?.Cancel();
        _findCts = new CancellationTokenSource();
        var ct = _findCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(300, ct);
                await RunFindAsync(FindQuery, IsReplaceMode);
            }
            catch (OperationCanceledException) { }
        }, ct);
    }

    // -------------------------------------------------------------------------
    // Spelling (Live + Whole-Book Review)

    public HashSet<string> SpellingNames =>
        SpellingRules.NameParts(WikiEntries.SelectMany(w => w.Names).Concat(Book.Manifest.Words ?? []));

    public HashSet<string> KeptWords =>
        new((Book.Manifest.Words ?? []).Concat(_ignoredWords), StringComparer.Ordinal);

    public void RefreshSpellingVocabulary()
    {
        SpellChecker.SetLanguage(Book.Manifest.Language);
        SpellChecker.SetAllowed((Book.Manifest.Words ?? []).Concat(WikiEntries.SelectMany(w => w.Names)).Concat(_ignoredWords));
        ScheduleSpellCheck(0);
    }

    public void ScheduleSpellCheck(int delayMs = 700)
    {
        _spellCts?.Cancel();
        _spellCts = new CancellationTokenSource();
        var ct = _spellCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                if (delayMs > 0) await Task.Delay(delayMs, ct);
                await CheckSpellingNowAsync();
            }
            catch (OperationCanceledException) { }
        }, ct);
    }

    public async Task CheckSpellingNowAsync()
    {
        if (Editor is not { IsReady: true }) return;
        if (!_settings.CheckSpelling || SelectedSceneId is null)
        {
            CurrentHints = [];
            await Editor.SetMisspellingsAsync([], []);
            return;
        }

        try
        {
            var text = await Editor.GetTextAsync();
            var misspellings = SpellChecker.Misspellings(text);
            CurrentHints = SpellChecker.ApostropheHints(text, SpellingNames, KeptWords);
            await Editor.SetMisspellingsAsync(misspellings, CurrentHints);
        }
        catch { /* ignore */ }
    }

    public void AllowWord(string word)
    {
        Book.AllowWord(word);
        HasChangesSinceVersion = true;
        RefreshSpellingVocabulary();
        SpellingReview.Drop(word, SpellChecker.IsMisspelled);
        Notify(nameof(SpellingReview));
    }

    public void IgnoreWord(string word)
    {
        _ignoredWords.Add(word);
        RefreshSpellingVocabulary();
        SpellingReview.Drop(word, SpellChecker.IsMisspelled);
        Notify(nameof(SpellingReview));
    }

    public void LearnWord(string word)
    {
        SpellChecker.Learn(word);
        RefreshSpellingVocabulary();
        SpellingReview.Drop(word, SpellChecker.IsMisspelled);
        Notify(nameof(SpellingReview));
    }

    public async Task ReviewWholeBookSpellingAsync()
    {
        if (IsReviewingSpelling) return;
        IsReviewingSpelling = true;
        Notify(nameof(IsReviewingSpelling));
        try
        {
            await PersistAsync();
            var scenes = new List<(string, string, SpellingReview.Finds)>();
            var names = SpellingNames;
            var kept = KeptWords;
            foreach (var id in Book.Manifest.TextIds)
            {
                try
                {
                    var body = Book.ReadScene(id).Body;
                    var finds = new SpellingReview.Finds(
                        SpellChecker.Misspellings(body),
                        SpellChecker.ApostropheHints(body, names, kept));
                    scenes.Add((id, body, finds));
                }
                catch { }
            }
            SpellingReview = new SpellingReview(scenes);
            SpellingReviewedAt = DateTimeOffset.Now;
        }
        finally
        {
            IsReviewingSpelling = false;
            Notify(nameof(IsReviewingSpelling));
            Notify(nameof(SpellingReview));
        }
    }

    public async Task ReplaceSpellingIssueEverywhereAsync(SpellingIssue issue, string replacement)
    {
        await PersistAsync();
        var replaced = 0;
        var names = SpellingNames;
        var kept = KeptWords;

        foreach (var sid in Book.Manifest.TextIds.Where(issue.SceneIds.Contains))
        {
            var isOpen = sid == SelectedSceneId;
            var sc = Book.ReadScene(sid);
            var text = isOpen && Editor is { IsReady: true } ? await Editor.GetTextAsync() : sc.Body;
            var finds = new SpellingReview.Finds(
                SpellChecker.Misspellings(text),
                SpellChecker.ApostropheHints(text, names, kept));
            var ranges = finds.RangesOf(issue.Word);
            if (ranges.Count == 0) continue;

            var updated = SpellingReview.Replacing(ranges, text, replacement);
            if (isOpen && Editor is { IsReady: true })
            {
                await Editor.ReplaceRangesAsync(ranges, replacement);
            }
            else
            {
                sc.Body = updated;
                Book.WriteScene(sc);
            }
            replaced += ranges.Count;

            var newFinds = new SpellingReview.Finds(
                SpellChecker.Misspellings(updated),
                SpellChecker.ApostropheHints(updated, names, kept));
            SpellingReview.Update(sid, updated, newFinds);
        }

        await PersistAsync();
        Notify(nameof(SpellingReview));
        ShowToast(SpellingIssue.Replaced(issue.Word, replacement, replaced));
    }

    // -------------------------------------------------------------------------
    // Wiki, Quotes, Sync, Backups, Stamps

    public async Task ReloadWikiAsync()
    {
        WikiEntries = Book.Wiki.Entries();
        RefreshSpellingVocabulary();
        if (Editor is { IsReady: true })
            await Editor.SetWikiTermsAsync(WikiEntries);
        WikiChanged?.Invoke();
    }

    public async Task<int> ConvertAllQuotesAsync(QuoteStyle style)
    {
        await TakeSnapshotAsync();
        await PersistAsync();
        var marks = 0;
        var scenes = 0;
        foreach (var id in Book.Manifest.TextIds)
        {
            var isOpen = id == SelectedSceneId;
            var sc = Book.ReadScene(id);
            var text = isOpen && Editor is { IsReady: true } ? await Editor.GetTextAsync() : sc.Body;
            var converted = Typography.Quotes(text, style);
            var delta = Typography.Changes(text, converted);
            if (delta == 0) continue;
            marks += delta;
            scenes++;

            if (isOpen && Editor is { IsReady: true })
                await Editor.ReplaceTextAsync(converted);
            else
            {
                sc.Body = converted;
                Book.WriteScene(sc);
            }
        }
        await PersistAsync();
        ShowToast(QuoteConversion.Done(marks, scenes));
        return marks;
    }

    public async Task ToggleOwnBookMarkAsync(bool ownBook)
    {
        CriticMarkup.OwnBookMark.Set(ownBook, Book.DirectoryPath);
        if (Editor is { IsReady: true })
            await Editor.SetCommentAuthorAsync(EffectiveCommentAuthor);
        Notify(nameof(IsOwnBookMarked));
        Notify(nameof(EffectiveCommentAuthor));
        NotesChanged?.Invoke();
    }

    public async Task SyncAsync(bool integrate = true, bool silent = false)
    {
        if (RemoteUrl is null) return;
        ServerState = ServerSyncState.Syncing;
        ServerStatusError = null;
        Notify(nameof(ServerState));

        try
        {
            await PersistAsync();
            var result = await Book.SyncAsync(_settings.DeviceId, integrate);
            LastSyncTime = DateTimeOffset.Now;

            if (result.NeedsMerge) ServerState = ServerSyncState.NeedsMerge;
            else if (result.ServerHasNew) ServerState = ServerSyncState.ServerHasNew;
            else ServerState = ServerSyncState.Idle;

            if (result.ChangedFiles)
            {
                await RefreshMetadataAsync();
                if (SelectedSceneId is not null)
                    await LoadSceneIntoEditorAsync(SelectedSceneId);
            }

            if (!silent)
            {
                var msg = result.PulledVersions > 0
                    ? $"Abgeglichen ({result.PulledVersions} neue Version(en) geholt)."
                    : result.Pushed ? "Mit dem Server abgeglichen." : "Bereits auf dem neuesten Stand.";
                ShowToast(msg);
            }
        }
        catch (SyncException ex) when (ex.Kind == SyncErrorKind.UntrustedServer)
        {
            ServerState = ServerSyncState.Untrusted;
            UntrustedServerUrl = await Book.UntrustedServerAsync();
        }
        catch (Exception ex)
        {
            ServerState = ServerSyncState.Offline;
            ServerStatusError = ex.Message;
            _diagnostics.Record("Server-Abgleich: " + ex.Message);
            if (!silent) RaiseError(ex.Message);
        }
        finally
        {
            Notify(nameof(ServerState));
            Notify(nameof(LastSyncTime));
            Notify(nameof(UntrustedServerUrl));
        }
    }

    public async Task MaybeAutoBackupAsync()
    {
        if (!LocalState.AutoBackup) return;
        if (LocalState.LastAutoBackup is not null &&
            DateTimeOffset.Now - LocalState.LastAutoBackup.Value < BackupUtil.AutomaticInterval)
            return;

        try
        {
            var folder = LocalState.BackupFolder;
            Directory.CreateDirectory(folder);
            var zip = BackupUtil.FreeFile(folder, Book.Manifest.Title, Book.DirectoryPath);
            await Task.Run(() =>
            {
                BackupUtil.Create(Book.DirectoryPath, zip);
                BackupUtil.Rotate(folder, Book.Manifest.Title, Book.DirectoryPath, LocalState.BackupKeep);
            });
            LocalState.LastAutoBackup = DateTimeOffset.Now;
            LocalState.Save(Book.DirectoryPath);
            BackupWarning = null;
        }
        catch (Exception ex)
        {
            BackupWarning = $"Backup-Ordner nicht erreichbar ({ex.Message})";
        }
        Notify(nameof(BackupWarning));
    }

    public async Task<BookStamps.ProcessResult> ProcessStampsAsync(bool silent = false)
    {
        var res = await Book.Stamps.ProcessAsync(_settings.TimestampAuthorities);
        if (res.Added > 0)
        {
            AllStamps = await Book.Stamps.AllAsync();
            HistoryChanged?.Invoke();
            if (!silent) ShowToast($"{res.Added} Zeitstempel geholt.");
        }
        else if (!silent && res.Errors.Count > 0)
        {
            RaiseError(string.Join("\n", res.Errors));
        }
        return res;
    }

    public void DismissSyncBanner(bool remember)
    {
        if (remember)
        {
            LocalState.KeepInSyncedFolder = true;
            LocalState.Save(Book.DirectoryPath);
        }
        SyncFinding = null;
        Notify(nameof(SyncFinding));
    }

    public void DismissStetBanner(bool remember)
    {
        if (remember)
        {
            LocalState.KeepOldExtension = true;
            LocalState.Save(Book.DirectoryPath);
        }
        OffersNewExtension = false;
        Notify(nameof(OffersNewExtension));
    }

    public void DismissSigningBanner() { SigningProblem = null; Notify(nameof(SigningProblem)); }
    public void DismissRemovedSettingsBanner() { RemovedGitSettings = []; Notify(nameof(RemovedGitSettings)); }
    public void DismissHealthBanner() { HealthWarning = null; Notify(nameof(HealthWarning)); }

    public void ShowToast(string message, string? commit = null) =>
        ToastChanged?.Invoke(new ToastNotice(message, commit));

    public void RaiseError(string message)
    {
        _diagnostics.Record(message);
        ErrorOccurred?.Invoke(message);
    }

    private void Notify([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private void NotifyAll() => Notify(string.Empty);

    public async Task CloseAsync()
    {
        await TakeSnapshotAsync();
        Dispose();
    }

    public void Dispose()
    {
        _autosaveCts?.Cancel();
        _spellCts?.Cancel();
        _findCts?.Cancel();
        _snapshotCts?.Cancel();
        _snapshotTimer?.Dispose();
        SpellChecker.Dispose();
    }
}
