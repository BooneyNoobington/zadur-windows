using System.Text;
using Xunit;
using Zadur.Core.Books;
using Zadur.Core.Git;
using Zadur.Core.Model;
using Zadur.Core.Platform;
using Zadur.Core.Zip;

namespace Zadur.Core.Tests;

public sealed class GitBookIntegrationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zadur-int-{Guid.NewGuid():N}");

    public GitBookIntegrationTests()
    {
        Directory.CreateDirectory(_root);
        RepositoryGuard.ClearCache();
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    [Fact]
    public async Task BookLifecycle_VersionsSnapshotsHistoryAndBackup_WorkEndToEnd()
    {
        var bookDir = Path.Combine(_root, "Leuchtturm.crea");
        var book = await Book.CreateAsync(bookDir, "Der Leuchtturm", "Mara Author", "de");

        var firstId = book.Manifest.SceneIds[0];
        var scene = book.ReadScene(firstId);
        scene.Title = "Ankunft";
        scene.Body = "Der Wind kam von Westen über das Meer.\n";
        book.WriteScene(scene);

        var save = await book.SaveVersionAsync(activeMinutes: 12);
        Assert.NotNull(save);
        Assert.Equal(8, save!.WordsDelta);

        // Edit without saving a version -> take safety-net snapshot
        scene.Body += "Ein fernes Licht flackerte am Horizont.\n";
        book.WriteScene(scene);
        var snap = await book.SnapshotAsync("win-dev-1");
        Assert.NotNull(snap);

        // Snapshot again without changes -> no-op
        Assert.Null(await book.SnapshotAsync("win-dev-1"));

        var history = await book.HistoryOfSceneAsync(firstId, "win-dev-1");
        Assert.True(history.Count >= 2);
        Assert.True(history[0].IsSnapshot);
        Assert.Contains("Licht flackerte", await book.TextOfAsync(history[0]) ?? "");

        // Stats reflect active minutes and words
        var stats = await book.WritingStatsAsync();
        Assert.NotEmpty(stats.Progress);
        Assert.True(stats.Days.Sum(d => d.Minutes) >= 12);

        // Backup & restore
        var backupDir = Path.Combine(_root, "Backups");
        Directory.CreateDirectory(backupDir);
        var zipPath = BackupUtil.FreeFile(backupDir, book.Manifest.Title, book.DirectoryPath);
        BackupUtil.Create(book.DirectoryPath, zipPath);
        BackupUtil.Verify(zipPath);

        var listed = BackupUtil.List(backupDir, book.Manifest.Title, book.DirectoryPath);
        Assert.Single(listed);

        var restoredDir = BackupUtil.Restore(zipPath, Path.Combine(_root, "Restored"));
        var restored = new Book(restoredDir);
        Assert.Equal("Der Leuchtturm", restored.Manifest.Title);
        Assert.Contains("Licht flackerte", restored.ReadScene(firstId).Body);
    }

    [Fact]
    public async Task RepositoryGuard_StripsDangerousConfig_AndPreservesBackup()
    {
        var bookDir = Path.Combine(_root, "Fremd.crea");
        var book = await Book.CreateAsync(bookDir, "Fremdes Buch", "Autor", "de");

        var configPath = Path.Combine(bookDir, ".git", "config");
        var malicious = await File.ReadAllTextAsync(configPath) +
                        "\n[filter \"evil\"]\n\tsmudge = calc.exe\n[core]\n\tsshCommand = evil-cmd\n";
        await File.WriteAllTextAsync(configPath, malicious, new UTF8Encoding(false));

        List<string>? removedKeys = null;
        RepositoryGuard.OnRemoved = (_, keys) => removedKeys = keys;
        RepositoryGuard.ClearCache();

        // Next git call triggers RepositoryGuard automatically
        _ = await book.Git.HeadCommitAsync();

        Assert.NotNull(removedKeys);
        Assert.Contains("filter.evil.smudge", removedKeys!);
        Assert.Contains("core.sshcommand", removedKeys!);
        Assert.True(File.Exists(Path.Combine(bookDir, ".git", "config.entfernt")));
        var sanitized = await File.ReadAllTextAsync(configPath);
        Assert.DoesNotContain("calc.exe", sanitized);
        Assert.DoesNotContain("evil-cmd", sanitized);
    }

    [Fact]
    public async Task Experiments_AdoptWithProseConflict_ResolvesAndCreatesMergeCommit()
    {
        var bookDir = Path.Combine(_root, "Konflikt.crea");
        var book = await Book.CreateAsync(bookDir, "Konflikt", "Autor", "de");
        var sid = book.Manifest.SceneIds[0];

        var s = book.ReadScene(sid);
        s.Title = "Szene 1";
        s.Body = "Anfang.\n\nDie alte Mitte.\n\nEnde.\n";
        book.WriteScene(s);
        await book.SaveVersionAsync();

        var expBranch = await book.StartExperimentAsync("Neues Ende", carryChanges: false);
        s = book.ReadScene(sid);
        s.Body = "Anfang.\n\nDie Experiment-Mitte.\n\nEnde.\n";
        book.WriteScene(s);
        await book.SaveVersionAsync();

        await book.SwitchToAsync("main");
        s = book.ReadScene(sid);
        s.Body = "Anfang.\n\nDie Haupt-Mitte.\n\nEnde.\n";
        book.WriteScene(s);
        await book.SaveVersionAsync();

        var adopt = await book.AdoptAsync(expBranch);
        var conflicts = Assert.IsType<AdoptionResult.Conflicts>(adopt);
        Assert.Single(conflicts.Items);
        var item = conflicts.Items[0];
        var textKind = Assert.IsType<MergeConflictKind.Text>(item.Kind);

        var decisions = new MergeDecisions();
        decisions.Passages[item.Path] = new Dictionary<int, MergeDecisions.Choice>
        {
            [0] = new MergeDecisions.Choice.Both()
        };
        var res = decisions.ResolutionFor(item);
        Assert.NotNull(res);
        await book.ResolveConflictAsync(item.Path, res!);

        var mergeCommit = await book.FinishAdoptionAsync();
        Assert.False(string.IsNullOrEmpty(mergeCommit));
        Assert.Null(await book.AdoptionInProgressAsync());

        var finalText = book.ReadScene(sid).Body;
        Assert.Contains("Die Haupt-Mitte.", finalText);
        Assert.Contains("Die Experiment-Mitte.", finalText);

        var graph = await book.HistoryGraphAsync();
        Assert.NotEmpty(graph);
        Assert.True(graph[0].IsMerge);
    }

    [Fact]
    public async Task Sync_ConnectsClonesAndSyncsAcrossTwoBooks()
    {
        var bareRepo = Path.Combine(_root, "server.git");
        Directory.CreateDirectory(bareRepo);
        var bareGit = new GitClient(bareRepo, isRepositoryRoot: false);
        await bareGit.RunAsync(["init", "--bare", "--quiet", "--initial-branch=main"]);

        var book1Dir = Path.Combine(_root, "PC1.crea");
        var book1 = await Book.CreateAsync(book1Dir, "Sync-Roman", "Autor", "de");
        var sid = book1.Manifest.SceneIds[0];
        var s = book1.ReadScene(sid);
        s.Body = "Erstes Kapitel auf PC 1.\n";
        book1.WriteScene(s);
        await book1.SaveVersionAsync();

        var check = await book1.CheckRemoteAsync(bareRepo);
        Assert.IsType<RemoteCheck.Empty>(check);

        var sync1 = await book1.ConnectAsync(bareRepo, "pc1");
        Assert.True(sync1.Pushed);

        // Clone to PC 2
        var book2Dir = Path.Combine(_root, "PC2.crea");
        var book2 = await Book.CloneAsync(bareRepo, book2Dir);
        Assert.Equal("Sync-Roman", book2.Manifest.Title);
        Assert.Contains("Erstes Kapitel auf PC 1.", book2.ReadScene(sid).Body);

        // Edit on PC 2 and sync
        var s2 = book2.ReadScene(sid);
        s2.Body += "Fortsetzung auf PC 2.\n";
        book2.WriteScene(s2);
        await book2.SaveVersionAsync();
        await book2.SyncAsync("pc2");

        // Sync on PC 1 -> pulls version cleanly
        var syncBack = await book1.SyncAsync("pc1");
        Assert.Equal(1, syncBack.PulledVersions);
        Assert.Contains("Fortsetzung auf PC 2.", book1.ReadScene(sid).Body);
    }

    [Fact]
    public async Task SampleBook_CreatesCompleteBook_AndExportsMarkdown()
    {
        var sampleDir = Path.Combine(_root, "Ein Sommer am See.crea");
        var book = await SampleBook.CreateAsync(sampleDir);

        Assert.Equal(SampleBook.Title, book.Manifest.Title);
        Assert.Equal(2, book.Manifest.Chapters.Count);
        Assert.Equal(4, book.Manifest.SceneIds.Count);
        Assert.Equal(2, book.Wiki.Entries().Count);
        Assert.Equal(2, book.Notes().Count); // 1 comment + 1 TODO
        Assert.Single(await book.ExperimentsAsync());
        Assert.Single(await book.MilestonesAsync());
        Assert.Contains(book.Timeline(), t => t.IsFlashback);

        // Copy / Save As
        var copyDir = Path.Combine(_root, "Kopie.crea");
        var copy = await book.CopyToAsync(copyDir, keepServer: false);
        Assert.Equal(book.Manifest.Title, copy.Manifest.Title);

        // Markdown export + export tag
        var exportFile = Path.Combine(_root, "out.md");
        var exported = await Exporter.ExportAsync(book, new ExportOptions(ExportFormat.Markdown, ExportQuotes.Guillemets), exportFile);
        Assert.True(File.Exists(exportFile));
        Assert.StartsWith(BookVersions.ExportTagPrefix, exported.Tag);
        var content = await File.ReadAllTextAsync(exportFile, Encoding.UTF8);
        Assert.Contains("Ein Sommer am See", content);
        Assert.DoesNotContain("{>>", content); // comments stripped
    }

    [Fact]
    public async Task Importer_ImportsFolderWithCrlfAndBookYaml()
    {
        var src = Path.Combine(_root, "LegacyBook");
        Directory.CreateDirectory(Path.Combine(src, "Szenen"));
        await File.WriteAllTextAsync(Path.Combine(src, "book.yaml"), """
            book:
              source: Szenen
            metadata:
              title: "Altes Werk"
              author: "Max"
              lang: de
            chapters:
              - title: "Erstes"
                scenes: ["Start"]
            """);
        await File.WriteAllTextAsync(Path.Combine(src, "Szenen", "Start.md"), "Hallo Welt.\r\nZweite Zeile.\r\n");

        var dest = Path.Combine(_root, "Altes Werk.crea");
        var report = await Importer.ImportFolderAsync(src, dest);
        Assert.Equal("Altes Werk", report.Title);
        Assert.Equal(1, report.Chapters);
        Assert.Equal(1, report.Scenes);
        Assert.Contains(report.Warnings, w => w.Contains("CRLF"));

        var imported = new Book(dest);
        var body = imported.ReadScene(imported.Manifest.SceneIds[0]).Body;
        Assert.DoesNotContain("\r\n", body);
        Assert.Contains("Hallo Welt.\nZweite Zeile.", body);
    }

    [Fact]
    public async Task AskpassServer_AnswersLoginOverNamedPipe()
    {
        var login = new ServerLogin("autorin", "geheim-123!");
        using var server = new AskpassServer(login);
        var helper = Tools.AskpassExecutable;
        Assert.NotNull(helper);

        var userRes = await Tools.RunAsync(helper!, ["Username for 'https://git.example.org':"], environment: server.EnvironmentVariables);
        Assert.True(userRes.ExitCode == 0, $"Askpass failed ({userRes.ExitCode}): {userRes.StdErr}");
        Assert.Equal("autorin", userRes.Text.Trim());

        var passRes = await Tools.RunAsync(helper!, ["Password for 'https://autorin@git.example.org':"], environment: server.EnvironmentVariables);
        Assert.True(passRes.ExitCode == 0, $"Askpass failed ({passRes.ExitCode}): {passRes.StdErr}");
        Assert.Equal("geheim-123!", passRes.Text.Trim());

        // Must refuse SSH key passphrases or unknown prompts
        var unknownRes = await Tools.RunAsync(helper!, ["Enter passphrase for key '/id_ed25519':"], environment: server.EnvironmentVariables);
        Assert.True(unknownRes.ExitCode == 0, $"Askpass failed ({unknownRes.ExitCode}): {unknownRes.StdErr}");
        Assert.Equal(string.Empty, unknownRes.Text.Trim());
    }

    [Fact]
    public void Safety_DetectsMarkerSyncServices_AndConflictCopies()
    {
        var cloudDir = Path.Combine(_root, "SyncRoot");
        var bookDir = Path.Combine(cloudDir, "MeinBuch.crea");
        Directory.CreateDirectory(bookDir);
        File.WriteAllText(Path.Combine(cloudDir, ".stfolder"), "");

        var finding = SyncLocation.Detect(bookDir, _root);
        Assert.NotNull(finding);
        Assert.Equal("Syncthing", finding!.Service);

        File.WriteAllText(Path.Combine(bookDir, "a.md"), "1");
        File.WriteAllText(Path.Combine(bookDir, "a 2.md"), "2");
        File.WriteAllText(Path.Combine(bookDir, "b (conflicted copy 2026).md"), "3");

        var conflicts = HealthCheck.FindConflictCopies(bookDir);
        Assert.Equal(2, conflicts.Count);
    }
}
