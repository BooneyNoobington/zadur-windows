using System.Text;
using Zadur.Core.Crypto;
using Zadur.Core.Git;
using Zadur.Core.Model;
using Zadur.Core.Platform;
using Zadur.Core.Zip;

namespace Zadur.Core.Books;

public sealed class BookException(string message) : Exception(message);

public sealed record SaveResult(string Commit, string Subject, int WordsDelta);

public sealed record WikiImportResult(List<string> Added, List<string> Skipped);

public sealed partial class Book
{
    public const string FileExtension = ".crea";
    public const string LegacyFileExtension = ".stet";
    public const string RemoteName = "origin";
    private const string KeyConfigName = "stet.sshKey";

    private static readonly UTF8Encoding Utf8NoBom = new(false);

    public string DirectoryPath { get; }
    public GitClient Git { get; }
    public Manifest Manifest { get; private set; }
    private string _writtenManifestYaml;

    public BookVersions Versions => new(Git);
    public WikiFolder Wiki => new(DirectoryPath);
    public FeedbackFolder Feedback => new(DirectoryPath);
    public BookSigners SignersStore => new(DirectoryPath);
    public BookStamps Stamps => new(Git, DirectoryPath, Manifest.Authors.FirstOrDefault() ?? "Zadur");

    public Book(string directoryPath)
    {
        var full = Path.GetFullPath(directoryPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var manifestPath = Path.Combine(full, Manifest.FileName);
        if (!File.Exists(manifestPath))
            throw new BookException($"„{Path.GetFileName(full)}“ ist kein Zadur-Buch (manuscript.yaml fehlt).");

        var yaml = File.ReadAllText(manifestPath, Encoding.UTF8);
        DirectoryPath = full;
        Git = new GitClient(full, isRepositoryRoot: true);
        Manifest = Manifest.Parse(yaml);
        _writtenManifestYaml = yaml;
        WindowsShell.MarkBookFolder(full);
    }

    public static async Task<Book> CreateAsync(string destinationDir, string title, string author, string language = "de")
    {
        var full = Path.GetFullPath(destinationDir);
        if (Directory.Exists(full) || File.Exists(full))
            throw new BookException($"„{Path.GetFileName(full)}“ existiert bereits.");

        Directory.CreateDirectory(Path.Combine(full, SceneFile.Folder));
        var (manifest, scene, message) = Manifest.NewBook(title, author, language);

        await File.WriteAllTextAsync(Path.Combine(full, Manifest.FileName), manifest.ToYaml(), Utf8NoBom);
        await File.WriteAllTextAsync(ScenePath(full, scene.Id), scene.Serialized(), Utf8NoBom);
        await WriteGitignoreAsync(full);

        var git = new GitClient(full, isRepositoryRoot: true);
        await git.InitRepositoryAsync();
        var identity = await git.IdentityArgumentsAsync(string.IsNullOrWhiteSpace(author) ? "Zadur" : author);
        await git.CommitAllAsync(message, identity);

        return new Book(full);
    }

    public static Task WriteGitignoreAsync(string bookDir) =>
        File.WriteAllTextAsync(Path.Combine(bookDir, ".gitignore"), Manifest.Gitignore, Utf8NoBom);

    public static string SceneRelativePath(string id) => $"{SceneFile.Folder}/{id}.md";
    public static string ScenePath(string bookDir, string id) => Path.Combine(bookDir, SceneFile.Folder, id + ".md");
    public string GetScenePath(string id) => ScenePath(DirectoryPath, id);

    public SceneFile ReadScene(string id)
    {
        var path = GetScenePath(id);
        if (!File.Exists(path))
            throw new BookException($"Die Szenendatei scenes/{id}.md fehlt.");
        return SceneFile.Parse(id, File.ReadAllText(path, Encoding.UTF8));
    }

    public bool WriteScene(SceneFile scene)
    {
        var bytes = Utf8NoBom.GetBytes(scene.Serialized());
        var target = GetScenePath(scene.Id);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if (File.Exists(target) && File.ReadAllBytes(target).AsSpan().SequenceEqual(bytes))
            return false;

        var tmp = Path.Combine(Path.GetDirectoryName(target)!, $".{scene.Id}.zadur-{Guid.NewGuid():N}");
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, target, overwrite: true);
        return true;
    }

    public List<string> UnplacedSceneIds()
    {
        var dir = Path.Combine(DirectoryPath, SceneFile.Folder);
        if (!Directory.Exists(dir)) return [];
        var known = Manifest.SceneIds.Concat(Manifest.PageSceneIds).ToHashSet(StringComparer.Ordinal);
        return Directory.EnumerateFiles(dir, "*.md")
            .Select(f => Path.GetFileNameWithoutExtension(f))
            .Where(id => !known.Contains(id))
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();
    }

    public void UpdateManifest(Action<Manifest> change)
    {
        change(Manifest);
        SaveManifest();
    }

    public void Reload()
    {
        var yaml = File.ReadAllText(Path.Combine(DirectoryPath, Manifest.FileName), Encoding.UTF8);
        Manifest = Manifest.Parse(yaml);
        _writtenManifestYaml = yaml;
    }

    private void SaveManifest()
    {
        var yaml = Manifest.ToYaml();
        if (yaml == _writtenManifestYaml) return;
        var path = Path.Combine(DirectoryPath, Manifest.FileName);
        var tmp = Path.Combine(DirectoryPath, $".manuscript.zadur-{Guid.NewGuid():N}");
        File.WriteAllText(tmp, yaml, Utf8NoBom);
        File.Move(tmp, path, overwrite: true);
        _writtenManifestYaml = yaml;
    }

    public SceneFile AddScene(string chapterId, string? afterSceneId = null)
    {
        var id = Manifest.NewSceneId(UnplacedSceneIds());
        var scene = new SceneFile(id);
        WriteScene(scene);
        if (!File.Exists(GetScenePath(id)))
            File.WriteAllBytes(GetScenePath(id), []);
        UpdateManifest(m => m.InsertScene(id, chapterId, afterSceneId));
        return scene;
    }

    public Chapter AddChapter(string title, string? afterChapterId = null)
    {
        var sceneId = Manifest.NewSceneId(UnplacedSceneIds());
        Directory.CreateDirectory(Path.Combine(DirectoryPath, SceneFile.Folder));
        File.WriteAllBytes(GetScenePath(sceneId), []);
        var chapter = new Chapter(Manifest.NewChapterId(), title, [sceneId]);
        UpdateManifest(m => m.InsertChapter(chapter, afterChapterId));
        return chapter;
    }

    public SceneFile AddPage(PageKind kind)
    {
        var id = Manifest.NewSceneId(UnplacedSceneIds());
        var scene = new SceneFile(id) { Title = kind.Title(Manifest.Language) };
        WriteScene(scene);
        UpdateManifest(m => m.InsertPage(new BookPage(kind, id)));
        return scene;
    }

    public void DeleteScene(string id)
    {
        UpdateManifest(m => m.RemoveScene(id));
        var path = GetScenePath(id);
        if (File.Exists(path))
            File.Delete(path);
    }

    public int WordsOfScene(string id)
    {
        try { return TextStats.Words(ReadScene(id).Body); }
        catch { return 0; }
    }

    public int TotalWords() => Manifest.SceneIds.Sum(WordsOfScene);

    // -------------------------------------------------------------------------
    // History, Versions & Snapshots

    public async Task<bool> StartHistoryIfNeededAsync()
    {
        if (Directory.Exists(Path.Combine(DirectoryPath, ".git")))
            return false;

        var ignorePath = Path.Combine(DirectoryPath, ".gitignore");
        if (File.Exists(ignorePath))
        {
            var existing = await File.ReadAllTextAsync(ignorePath, Encoding.UTF8);
            var lines = existing.Split('\n').Select(l => l.Trim());
            if (!lines.Any(l => l is ".local" or ".local/" or "/.local" or "/.local/"))
            {
                var sep = existing.Length == 0 || existing.EndsWith('\n') ? "" : "\n";
                await File.WriteAllTextAsync(ignorePath, existing + sep + $"{SceneFile.DeviceFolder}/\n", Utf8NoBom);
            }
        }
        else
        {
            await WriteGitignoreAsync(DirectoryPath);
        }

        await Git.InitRepositoryAsync();
        var identity = await Git.IdentityArgumentsAsync(Manifest.Authors.FirstOrDefault() ?? "Zadur");
        await Git.CommitAllAsync($"Verlauf begonnen\n\nCrea-Words: {TotalWords()}\n", identity);
        WindowsShell.MarkBookFolder(DirectoryPath);
        return true;
    }

    public async Task AdoptCreaNamesAsync()
    {
        var oldPrefix = Snapshots.LegacyPrefix;
        var oldRefs = await Git.RefsMatchingAsync(oldPrefix.TrimEnd('/'));
        foreach (var old in oldRefs)
        {
            if (!old.StartsWith(oldPrefix, StringComparison.Ordinal)) continue;
            var device = old[oldPrefix.Length..];
            var target = Snapshots.Ref(device);
            if (await Git.ResolveAsync(target) is null && await Git.ResolveAsync(old) is { } sha)
                await Git.RunAsync(["update-ref", target, sha]);
            if (await Git.ResolveAsync(target) is not null)
                await Git.RunAsync(["update-ref", "-d", old]);
        }
    }

    public async Task<SaveResult?> SaveVersionAsync(
        int? activeMinutes = null,
        string? customSubject = null,
        IEnumerable<string>? extraTrailers = null)
    {
        if (await Git.ResolveAsync("MERGE_HEAD") is not null)
            throw new ExperimentException("Es läuft gerade eine Übernahme. Bitte erst abschließen oder abbrechen.");

        var changed = await Git.ChangedPathsAsync();
        if (changed.Count == 0) return null;

        var before = new Dictionary<string, byte[]?>(StringComparer.Ordinal);
        foreach (var path in VersionMessage.ComparedPaths(changed))
            before[path] = await Git.ShowAsync(path, "HEAD");

        var msg = new VersionMessage(
            changed,
            Manifest,
            before,
            id => { try { return ReadScene(id); } catch { return null; } },
            TotalWords(),
            activeMinutes,
            customSubject,
            extraTrailers);

        var identity = await Git.IdentityArgumentsAsync(Manifest.Authors.FirstOrDefault() ?? "Zadur");
        var commit = await Git.CommitAllAsync(msg.Text, identity);
        return new SaveResult(commit, msg.Subject, msg.WordsDelta);
    }

    public Task<string?> SnapshotAsync(string device) =>
        Versions.SnapshotAsync(device, Manifest.Authors.FirstOrDefault() ?? "Zadur");

    public Task<List<SceneVersion>> HistoryOfSceneAsync(string sceneId, string? device = null) =>
        Versions.HistoryOfSceneAsync(sceneId, device);

    public Task<string?> TextOfAsync(SceneVersion version) => Versions.TextOfAsync(version);

    public Task<WritingStats> WritingStatsAsync() => Versions.WritingStatsAsync(DirectoryPath);

    public List<TimelineEntry> Timeline() =>
        TimelineBuilder.Build(Manifest, id => { try { return ReadScene(id); } catch { return null; } });

    public async Task<List<GraphRow>> HistoryGraphAsync(int limit = 500)
    {
        var commits = await Git.LogRawAsync(["--branches"], limit: limit);
        if (commits.Count == 0) return [];

        var orderRes = await Git.RunAsync(["rev-list", "--topo-order", "--branches", $"--max-count={commits.Count}"]);
        var byHash = commits.GroupBy(c => c.Hash).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var ordered = orderRes.Text
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(byHash.ContainsKey)
            .Select(h => byHash[h])
            .ToList();

        var main = await Versions.MainBranchAsync();
        var mainTip = await Git.ResolveAsync("refs/heads/" + main);
        var layout = HistoryLayout.ComputeRows(ordered, mainTip);

        var mainLineRes = await Git.RunAsync(["rev-list", "--first-parent", "refs/heads/" + main], allowedStatus: new HashSet<int> { 0, 128 });
        var mainLine = mainLineRes.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);

        var tips = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        void AddTip(string hash, string label)
        {
            if (!tips.TryGetValue(hash, out var list)) { list = []; tips[hash] = list; }
            list.Add(label);
        }

        if (mainTip is not null) AddTip(mainTip, "Hauptfassung");
        foreach (var exp in await Versions.ExperimentsAsync())
            AddTip(exp.Tip, exp.IsShelved ? $"{exp.Name} (abgelegt)" : exp.Name);

        var milestonesByCommit = (await Versions.MilestonesAsync())
            .GroupBy(m => m.Commit)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        var rows = new List<GraphRow>(ordered.Count);
        for (var i = 0; i < ordered.Count; i++)
        {
            var c = ordered[i];
            var l = layout[i];
            rows.Add(new GraphRow(
                c, l.Lane, l.Passing, l.Incoming, l.Outgoing,
                mainLine.Contains(c.Hash),
                tips.GetValueOrDefault(c.Hash) ?? [],
                milestonesByCommit.GetValueOrDefault(c.Hash) ?? []));
        }
        return rows;
    }

    // -------------------------------------------------------------------------
    // Experiments & Milestones convenience wrappers

    public Task<string> MainBranchAsync() => Versions.MainBranchAsync();
    public async Task<string> CurrentBranchAsync() => await Git.CurrentBranchAsync() ?? await MainBranchAsync();
    public Task<string> DisplayNameAsync(string branch) => Versions.DisplayNameAsync(branch);
    public Task<List<Experiment>> ExperimentsAsync() => Versions.ExperimentsAsync();
    public Task<ExperimentChanges> ExperimentChangesAsync(string branch) => Versions.ChangesInAsync(branch);
    public Task<List<Milestone>> MilestonesAsync() => Versions.MilestonesAsync();

    public async Task<string> StartExperimentAsync(string name, bool carryChanges)
    {
        if (await AdoptionInProgressAsync() is not null)
            throw new ExperimentException("Es läuft gerade eine Übernahme.");
        var branch = await Versions.StartExperimentAsync(name, carryChanges, async () => { await SaveVersionAsync(); });
        Reload();
        return branch;
    }

    public async Task SwitchToAsync(string branch)
    {
        if (await AdoptionInProgressAsync() is not null)
            throw new ExperimentException("Es läuft gerade eine Übernahme.");
        await Versions.SwitchToAsync(branch, async () => { await SaveVersionAsync(); });
        Reload();
    }

    public async Task<string> ShelveAsync(string branch)
    {
        if (await AdoptionInProgressAsync() is not null)
            throw new ExperimentException("Es läuft gerade eine Übernahme.");
        var moved = await Versions.ShelveAsync(branch, async () => { await SaveVersionAsync(); });
        Reload();
        return moved;
    }

    public Task<string> UnshelveAsync(string branch) => Versions.UnshelveAsync(branch);

    public Task<Milestone> SetMilestoneAsync(string name, string? note = null) =>
        Versions.SetMilestoneAsync(name, note, Manifest.Authors.FirstOrDefault() ?? "Zadur", async () => { await SaveVersionAsync(); });

    // -------------------------------------------------------------------------
    // Notes, Spelling word list, Cover, Wiki Transfer, Signing & Keys

    public List<NoteItem> Notes()
    {
        var items = new List<NoteItem>();
        foreach (var id in Manifest.TextIds)
        {
            try
            {
                var scene = ReadScene(id);
                items.AddRange(CriticMarkup.Notes(scene.Body, id, scene.DisplayTitle));
            }
            catch { /* missing scene */ }
        }
        return items;
    }

    public async Task<string?> WriterNameAsync()
    {
        var res = await Git.RunAsync(["config", "user.name"], allowedStatus: new HashSet<int> { 0, 1 });
        var name = res.ExitCode == 0 ? res.Text.Trim() : null;
        return string.IsNullOrEmpty(name) ? null : name;
    }

    public async Task<string?> ReaderNameAsync(string? fallback = null) =>
        CriticMarkup.CommentAuthor(await WriterNameAsync() ?? fallback ?? Environment.UserName, Manifest.Authors);

    public bool RemoveNote(NoteItem note)
    {
        var scene = ReadScene(note.SceneId);
        var updated = CriticMarkup.Removing(note, scene.Body);
        if (updated is null) return false;
        scene.Body = updated;
        WriteScene(scene);
        return true;
    }

    public void AllowWord(string word) => UpdateManifest(m => m.AllowWord(word));
    public void DisallowWord(string word) => UpdateManifest(m => m.DisallowWord(word));

    public string? CoverPath => CoverFile.CoverPath(DirectoryPath, Manifest);

    public void SetCover(string imagePath)
    {
        var rel = CoverFile.Write(imagePath, DirectoryPath, Manifest.Cover);
        UpdateManifest(m => m.Cover = rel);
        try { Directory.SetLastWriteTimeUtc(DirectoryPath, DateTime.UtcNow); } catch { /* ignore */ }
    }

    public void RemoveCover()
    {
        if (CoverPath is { } old && File.Exists(old))
        {
            try { File.Delete(old); } catch { /* ignore */ }
        }
        UpdateManifest(m => m.Cover = null);
    }

    public void ExportWiki(string destinationZip)
    {
        var entries = Wiki.Entries();
        if (entries.Count == 0)
            throw new BookException("Das Wiki enthält noch keine Einträge.");

        var tempDir = Path.Combine(Path.GetTempPath(), $"zadur-wiki-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            foreach (var e in entries)
                File.WriteAllText(Path.Combine(tempDir, e.Id + ".md"), e.Serialized(), Utf8NoBom);
            BackupUtil.PackFolder(tempDir, "Wiki", destinationZip);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { /* ignore */ }
        }
    }

    public WikiImportResult ImportWikiFrom(string sourcePath)
    {
        var tempDir = (string?)null;
        try
        {
            string scanDir;
            if (File.Exists(sourcePath) && sourcePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                tempDir = Path.Combine(Path.GetTempPath(), $"zadur-wiki-in-{Guid.NewGuid():N}");
                Directory.CreateDirectory(tempDir);
                BackupUtil.ExtractSafe(sourcePath, tempDir);
                scanDir = tempDir;
            }
            else if (Directory.Exists(sourcePath))
            {
                scanDir = sourcePath;
            }
            else
            {
                throw new BookException($"„{Path.GetFileName(sourcePath)}“ wurde nicht gefunden.");
            }

            var incoming = ReadWikiEntriesFromSource(scanDir);
            if (incoming.Count == 0)
                throw new BookException($"In „{Path.GetFileName(sourcePath)}“ wurden keine Wiki-Einträge gefunden.");

            var existing = Wiki.Entries();
            var existingNames = existing.SelectMany(e => e.Names).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var existingIds = existing.Select(e => e.Id.Normalize(NormalizationForm.FormC)).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var added = new List<string>();
            var skipped = new List<string>();

            foreach (var entry in incoming)
            {
                if (entry.Names.Any(existingNames.Contains))
                {
                    skipped.Add(entry.Title);
                    continue;
                }

                var baseId = entry.Id.Normalize(NormalizationForm.FormC);
                var id = baseId;
                var n = 2;
                while (existingIds.Contains(id))
                {
                    id = $"{baseId}-{n}";
                    n++;
                }
                existingIds.Add(id);
                foreach (var nm in entry.Names) existingNames.Add(nm);

                entry.Id = id;
                Wiki.Save(entry);
                added.Add(entry.Title);
            }

            return new WikiImportResult(added, skipped);
        }
        finally
        {
            if (tempDir is not null)
                try { Directory.Delete(tempDir, recursive: true); } catch { /* ignore */ }
        }
    }

    private static List<WikiEntry> ReadWikiEntriesFromSource(string dir)
    {
        var candidates = new List<string>
        {
            Path.Combine(dir, "wiki"),
            Path.Combine(dir, "Wiki"),
            dir
        };

        var subDirs = Directory.EnumerateDirectories(dir)
            .Where(d =>
            {
                var name = Path.GetFileName(d);
                return !name.StartsWith('.') && name != "__MACOSX";
            })
            .ToList();
        if (subDirs.Count == 1)
        {
            candidates.Add(Path.Combine(subDirs[0], "wiki"));
            candidates.Add(Path.Combine(subDirs[0], "Wiki"));
            candidates.Add(subDirs[0]);
        }

        foreach (var cand in candidates)
        {
            if (!Directory.Exists(cand)) continue;
            var mdFiles = Directory.EnumerateFiles(cand, "*.md").ToList();
            if (mdFiles.Count > 0)
            {
                return mdFiles
                    .Select(f => WikiEntry.Parse(Path.GetFileNameWithoutExtension(f).Normalize(NormalizationForm.FormC), File.ReadAllText(f, Encoding.UTF8)))
                    .ToList();
            }
        }
        return [];
    }

    public bool RegisterSigner(SigningSetup setup, string? label = null)
    {
        var pubLine = setup.SshPublicKey;
        if (pubLine is null) return false;
        var key = SshPublicKey.Parse(pubLine);
        if (key is null) return false;
        return SignersStore.Add(key, label ?? (string.IsNullOrEmpty(key.Comment) ? setup.Label : key.Comment));
    }

    public async Task<Dictionary<string, SignatureInfo>> SignaturesOfAsync(IReadOnlyList<string> revisions)
    {
        var keys = SignersStore.All().Select(s => s.Key).ToList();
        if (Signing.Current?.SshPublicKey is { } own && SshPublicKey.Parse(own) is { } ownKey)
            keys.Add(ownKey);
        return await Git.SignaturesOfAsync(revisions, keys);
    }

    public async Task<SshKey?> ZadurKeyAsync()
    {
        var res = await Git.RunAsync(["config", "--get", KeyConfigName], allowedStatus: new HashSet<int> { 0, 1 });
        var path = res.ExitCode == 0 ? res.Text.Trim() : null;
        if (path is null || !SshKey.IsOwnKey(path)) return null;
        try { return SshKey.Load(path); }
        catch { return null; }
    }

    public async Task UseKeyAsync(SshKey key)
    {
        await Git.RunAsync(["config", KeyConfigName, key.PrivateKeyPath]);
        await Git.RunAsync(["config", "core.sshCommand", key.SshCommand]);
    }

    public async Task<SshKey> CreateZadurKeyAsync()
    {
        var key = SshKey.Create(Manifest.Title);
        await UseKeyAsync(key);
        return key;
    }

    public async Task RemoveZadurKeyAsync()
    {
        var key = await ZadurKeyAsync();
        await ForgetZadurKeyAsync();
        key?.Delete();
    }

    public async Task ForgetZadurKeyAsync()
    {
        await Git.RunAsync(["config", "--unset", KeyConfigName], allowedStatus: new HashSet<int> { 0, 5 });
        await Git.RunAsync(["config", "--unset", "core.sshCommand"], allowedStatus: new HashSet<int> { 0, 5 });
    }
}
