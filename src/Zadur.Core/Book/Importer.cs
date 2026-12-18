using System.Text;
using YamlDotNet.RepresentationModel;
using Zadur.Core.Git;
using Zadur.Core.Model;

namespace Zadur.Core.Books;

public sealed class ImportException(string message) : Exception(message);

public sealed class ImportReport
{
    public string Title { get; set; } = string.Empty;
    public int Chapters { get; set; }
    public int Scenes { get; set; }
    public int Words { get; set; }
    public int CommitsKept { get; set; }
    public List<string> Experiments { get; set; } = [];
    public List<string> ShelvedExperiments { get; set; } = [];
    public List<string> FormerRemotes { get; set; } = [];
    public List<string> Moved { get; set; } = [];
    public List<string> Removed { get; set; } = [];
    public List<string> Warnings { get; set; } = [];
}

public static class Importer
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    private static readonly HashSet<string> ReplacedFiles = new(StringComparer.Ordinal)
    {
        "book.yaml", "build_book.py", "Makefile", "makefile", "README.md", ".gitignore"
    };

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".webp", ".heic", ".svg"
    };

    public static async Task<ImportReport> ImportFolderAsync(string sourceDir, string destinationDir)
    {
        var fullSource = Path.GetFullPath(sourceDir).TrimEnd(Path.DirectorySeparatorChar);
        var fullDest = Path.GetFullPath(destinationDir).TrimEnd(Path.DirectorySeparatorChar);
        if (Directory.Exists(fullDest) || File.Exists(fullDest))
            throw new ImportException($"„{Path.GetFileName(fullDest)}“ existiert bereits.");

        var report = new ImportReport();
        var sourceGit = new GitClient(fullSource, isRepositoryRoot: false);
        var prefixRes = await sourceGit.RunAsync(["rev-parse", "--show-prefix"], allowedStatus: new HashSet<int>());
        var isRepo = prefixRes.ExitCode == 0 && string.IsNullOrEmpty(prefixRes.Text.Trim());

        var destParent = Path.GetDirectoryName(fullDest)!;
        Directory.CreateDirectory(destParent);
        var git = new GitClient(fullDest, isRepositoryRoot: true);

        if (isRepo)
        {
            var parentGit = new GitClient(destParent, isRepositoryRoot: false);
            await parentGit.RunAsync(["clone", "--quiet", "--no-hardlinks", fullSource, fullDest]);
            report.Experiments = await CarryOverBranchesAsync(sourceGit, git);

            var remRes = await sourceGit.RunAsync(["remote", "-v"], allowedStatus: new HashSet<int> { 0, 1 });
            report.FormerRemotes = remRes.Text
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(l => l.EndsWith("(push)", StringComparison.Ordinal))
                .Select(l => l.Replace(" (push)", "", StringComparison.Ordinal))
                .ToList();

            await git.RunAsync(["remote", "remove", "origin"], allowedStatus: new HashSet<int> { 0, 2 });

            var srcExclude = Path.Combine(fullSource, ".git", "info", "exclude");
            if (File.Exists(srcExclude))
            {
                try
                {
                    var dstExclude = Path.Combine(fullDest, ".git", "info", "exclude");
                    Directory.CreateDirectory(Path.GetDirectoryName(dstExclude)!);
                    File.Copy(srcExclude, dstExclude, overwrite: true);
                }
                catch { /* ignore */ }
            }

            // Compare working files using destination's clean .git to avoid executing untrusted source configs
            var viewEnv = new Dictionary<string, string?> { ["GIT_WORK_TREE"] = fullSource };
            var dirtyRes = await git.RunAsync(["--no-optional-locks", "status", "--porcelain", "--ignore-submodules=all"], environment: viewEnv);
            if (!string.IsNullOrWhiteSpace(dirtyRes.Text))
            {
                var lsRes = await git.RunAsync(["ls-files", "-z", "--cached", "--others", "--exclude-standard"], environment: viewEnv);
                var files = lsRes.Text.Split('\0', StringSplitOptions.RemoveEmptyEntries);
                CopyWorkingFiles(fullSource, files, fullDest);
                report.Warnings.Add("Nicht gesicherte Änderungen aus dem Originalordner wurden mit übernommen.");
            }

            var countRes = await git.RunAsync(["rev-list", "--count", "HEAD"], allowedStatus: new HashSet<int> { 0, 128 });
            if (int.TryParse(countRes.Text.Trim(), out var commits))
                report.CommitsKept = commits;
        }
        else
        {
            Directory.CreateDirectory(fullDest);
            CopyWorkingFiles(fullSource, null, fullDest);
            await git.InitRepositoryAsync();
        }

        var ids = new IdMap();
        var summary = await ConvertWorkingTreeAsync(fullDest, Path.GetFileName(fullSource), ids, report);
        if (summary is null)
        {
            try { Directory.Delete(fullDest, recursive: true); } catch { /* ignore */ }
            throw new ImportException($"In „{Path.GetFileName(fullSource)}“ wurden keine Markdown-Szenen gefunden.");
        }

        report.Title = summary.Value.Title;
        report.Chapters = summary.Value.Chapters;
        report.Scenes = summary.Value.Scenes;
        report.Words = summary.Value.Words;

        if (isRepo && report.Experiments.Count > 0)
        {
            var main = await git.CurrentBranchAsync() ?? "main";
            var active = new List<string>();
            foreach (var name in report.Experiments)
            {
                var branch = BookVersions.ExperimentPrefix + name;
                if (await git.IsAncestorAsync(branch, "HEAD"))
                {
                    await git.RenameBranchAsync(branch, BookVersions.ShelvedPrefix + name);
                    report.ShelvedExperiments.Add(name);
                    continue;
                }

                await git.SwitchBranchAsync(branch);
                if (!File.Exists(Path.Combine(fullDest, Manifest.FileName)))
                {
                    var branchReport = new ImportReport();
                    await ConvertWorkingTreeAsync(fullDest, Path.GetFileName(fullSource), ids, branchReport);
                }
                active.Add(name);
            }
            await git.SwitchBranchAsync(main);
            report.Experiments = active;
        }

        return report;
    }

    private sealed class IdMap
    {
        private readonly Dictionary<string, string> _scenes = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _chapters = new(StringComparer.Ordinal);
        private HashSet<string> All => _scenes.Values.Concat(_chapters.Values).ToHashSet(StringComparer.Ordinal);

        public string Scene(string name)
        {
            var key = name.Normalize(NormalizationForm.FormC);
            if (_scenes.TryGetValue(key, out var existing)) return existing;
            var id = ZadurId.Make(avoiding: All);
            _scenes[key] = id;
            return id;
        }

        public string Chapter(string title)
        {
            if (_chapters.TryGetValue(title, out var existing)) return existing;
            var id = ZadurId.Make("c", All);
            _chapters[title] = id;
            return id;
        }
    }

    private sealed record BookConfig(
        string SceneFolder,
        string? Title,
        List<string> Authors,
        string? Language,
        string? Cover,
        string? Css,
        List<(string Title, List<string> Scenes)> Chapters);

    private static async Task<(string Title, int Chapters, int Scenes, int Words)?> ConvertWorkingTreeAsync(
        string destination, string sourceName, IdMap ids, ImportReport report)
    {
        var config = ReadBookConfig(destination);
        var sceneFolderName = config?.SceneFolder ?? string.Empty;
        var sceneFolder = string.IsNullOrEmpty(sceneFolderName) ? destination : Path.Combine(destination, sceneFolderName);
        var available = MarkdownFilesIn(sceneFolder);
        var used = new HashSet<string>(StringComparer.Ordinal);
        var structure = new List<StructureNode>();
        var moves = new List<(string File, string Title, string Id)>();

        string? Plan(string name)
        {
            var file = MatchFile(name, available);
            if (file is null || !used.Add(file))
            {
                report.Warnings.Add($"Szene „{name}“ steht in book.yaml, die Datei fehlt.");
                return null;
            }
            var id = ids.Scene(name);
            moves.Add((file, name, id));
            return id;
        }

        if (config is not null && config.Chapters.Count > 0)
        {
            foreach (var (chTitle, chScenes) in config.Chapters)
            {
                var sids = chScenes.Select(Plan).Where(x => x is not null).Cast<string>().ToList();
                structure.Add(StructureNode.FromChapter(new Chapter(ids.Chapter(chTitle), chTitle, sids)));
            }
        }

        var leftovers = available
            .Where(f => !used.Contains(f) && !(string.IsNullOrEmpty(sceneFolderName) && IsRootDocument(f)))
            .ToList();
        if (leftovers.Count > 0)
        {
            var title = structure.Count == 0 ? "Kapitel 1" : "Nicht zugeordnet";
            var sids = leftovers.Select(f => Plan(f[..^3])).Where(x => x is not null).Cast<string>().ToList();
            structure.Add(StructureNode.FromChapter(new Chapter(ids.Chapter(title), title, sids)));
            if (config is not null && title != "Kapitel 1")
                report.Warnings.Add($"{leftovers.Count} Szene(n) standen in keinem Kapitel und liegen jetzt in „{title}“.");
        }

        if (moves.Count == 0)
            return null;

        Directory.CreateDirectory(Path.Combine(destination, SceneFile.Folder));
        foreach (var (file, title, id) in moves)
            MoveScene(Path.Combine(sceneFolder, file), title, id, destination, report);

        if (!string.IsNullOrEmpty(sceneFolderName) && Directory.Exists(sceneFolder))
        {
            var remaining = Directory.EnumerateFileSystemEntries(sceneFolder)
                .Where(e => Path.GetFileName(e) != ".DS_Store")
                .ToList();
            if (remaining.Count == 0)
                try { Directory.Delete(sceneFolder, recursive: true); } catch { /* ignore */ }
        }

        var manifest = new Manifest
        {
            Title = config?.Title ?? Path.GetFileNameWithoutExtension(sourceName),
            Authors = config?.Authors ?? [],
            Language = config?.Language ?? "de",
            Structure = structure
        };

        TidyRemainingFiles(destination, sceneFolderName, config, manifest, report);
        await File.WriteAllTextAsync(Path.Combine(destination, Manifest.FileName), manifest.ToYaml(), Utf8NoBom);
        await Book.WriteGitignoreAsync(destination);

        var book = new Book(destination);
        var words = book.TotalWords();
        var chaptersCount = manifest.Chapters.Count;
        var scenesCount = manifest.SceneIds.Count;

        var bodyLines = new List<string> { $"Übernommen aus „{sourceName}“: {chaptersCount} Kapitel, {scenesCount} Szenen." };
        if (report.Removed.Count > 0)
            bodyLines.Add("Ersetzt durch Zadur (bleiben in der Historie): " + string.Join(", ", report.Removed));

        var msg = $"Nach Zadur übernommen\n\n{string.Join("\n", bodyLines)}\n\nCrea-Words: {words}\nZadur-Imported-From: {sourceName}\n";
        var git = new GitClient(destination, isRepositoryRoot: true);
        var identity = await git.IdentityArgumentsAsync(manifest.Authors.FirstOrDefault() ?? "Zadur");
        await git.CommitAllAsync(msg, identity);
        return (manifest.Title, chaptersCount, scenesCount, words);
    }

    private static BookConfig? ReadBookConfig(string folder)
    {
        var path = Path.Combine(folder, "book.yaml");
        if (!File.Exists(path)) return null;
        var root = YamlHelpers.ParseMapping(File.ReadAllText(path, Encoding.UTF8));
        if (root is null) return null;

        var bookMap = root.GetNode("book") as YamlMappingNode;
        var metaMap = root.GetNode("metadata") as YamlMappingNode;

        var authors = new List<string>();
        if (metaMap?.GetNode("author") is YamlScalarNode singleAuth && !string.IsNullOrWhiteSpace(singleAuth.Value))
            authors.Add(singleAuth.Value.Trim());
        else if (metaMap?.GetNode("author") is YamlSequenceNode seqAuth)
            authors.AddRange(seqAuth.Children.OfType<YamlScalarNode>().Select(s => s.Value?.Trim() ?? "").Where(v => v.Length > 0));

        var chapters = new List<(string, List<string>)>();
        if (root.GetNode("chapters") is YamlSequenceNode chSeq)
        {
            foreach (var chMap in chSeq.Children.OfType<YamlMappingNode>())
            {
                var title = chMap.GetString("title");
                if (string.IsNullOrWhiteSpace(title)) continue;
                var scenes = chMap.GetNode("scenes") is YamlSequenceNode sSeq
                    ? sSeq.Children.OfType<YamlScalarNode>().Select(s => s.Value ?? "").Where(v => v.Length > 0).ToList()
                    : [];
                chapters.Add((title, scenes));
            }
        }

        return new BookConfig(
            bookMap?.GetString("source") ?? "Szenen",
            metaMap?.GetString("title"),
            authors,
            metaMap?.GetString("lang"),
            bookMap?.GetString("cover"),
            bookMap?.GetString("css"),
            chapters);
    }

    private static List<string> MarkdownFilesIn(string folder)
    {
        if (!Directory.Exists(folder)) return [];
        return Directory.EnumerateFiles(folder)
            .Select(Path.GetFileName)
            .Where(n => n is not null && n.EndsWith(".md", StringComparison.OrdinalIgnoreCase) && !n.StartsWith('.'))
            .Cast<string>()
            .OrderBy(n => n.Normalize(NormalizationForm.FormC), StringComparer.Ordinal)
            .ToList();
    }

    private static string? MatchFile(string name, List<string> files)
    {
        var wanted = (name.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? name : name + ".md").Normalize(NormalizationForm.FormC);
        return files.FirstOrDefault(f => string.Equals(f.Normalize(NormalizationForm.FormC), wanted, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsRootDocument(string name) =>
        name.Equals("readme.md", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("license.md", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("changelog.md", StringComparison.OrdinalIgnoreCase);

    private static void MoveScene(string srcPath, string title, string id, string bookDir, ImportReport report)
    {
        var text = File.ReadAllText(srcPath, Encoding.UTF8);
        if (text.Contains("\r\n", StringComparison.Ordinal))
        {
            text = text.Replace("\r\n", "\n", StringComparison.Ordinal);
            report.Warnings.Add($"„{title}“: Windows-Zeilenumbrüche (CRLF) wurden auf LF vereinheitlicht.");
        }

        var existing = SceneFile.Parse(id, text);
        var scene = existing.Title is not null ? existing : new SceneFile(id, existing.Body, title);
        File.WriteAllText(Book.ScenePath(bookDir, id), scene.Serialized(), Utf8NoBom);
        File.Delete(srcPath);
    }

    private static void TidyRemainingFiles(string bookDir, string keepFolder, BookConfig? config, Manifest manifest, ImportReport report)
    {
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".git", SceneFile.Folder, Manifest.FileName, ".DS_Store", "desktop.ini"
        };
        if (!string.IsNullOrEmpty(keepFolder)) reserved.Add(keepFolder);

        string MoveEntry(string name, string targetSub)
        {
            var targetDir = Path.Combine(bookDir, targetSub);
            Directory.CreateDirectory(targetDir);
            var src = Path.Combine(bookDir, name);
            var dst = Path.Combine(targetDir, name);
            if (Directory.Exists(src)) Directory.Move(src, dst);
            else File.Move(src, dst, overwrite: true);
            report.Moved.Add($"{name} → {targetSub}/{name}");
            return $"{targetSub}/{name}";
        }

        var entries = Directory.EnumerateFileSystemEntries(bookDir)
            .Select(Path.GetFileName)
            .Where(n => n is not null && !reserved.Contains(n))
            .Cast<string>()
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        foreach (var name in entries)
        {
            var lower = name.ToLowerInvariant();
            if (ReplacedFiles.Contains(name))
            {
                var p = Path.Combine(bookDir, name);
                if (File.Exists(p)) File.Delete(p);
                if (name != ".gitignore") report.Removed.Add(name);
            }
            else if (name == config?.Cover || (config?.Cover is null && lower.StartsWith("cover.", StringComparison.Ordinal)))
            {
                manifest.Cover = MoveEntry(name, "assets");
            }
            else if (name == config?.Css || lower.EndsWith(".css", StringComparison.Ordinal))
            {
                var moved = MoveEntry(name, "assets");
                manifest.EpubCss ??= moved;
            }
            else if (lower.EndsWith(".md", StringComparison.Ordinal))
            {
                MoveEntry(name, WikiEntry.Folder);
            }
            else if (ImageExtensions.Contains(Path.GetExtension(name)))
            {
                MoveEntry(name, "assets");
            }
            else
            {
                MoveEntry(name, "imported");
            }
        }
    }

    private static async Task<List<string>> CarryOverBranchesAsync(GitClient source, GitClient dest)
    {
        var current = await source.CurrentBranchAsync();
        var refs = (await source.RefsMatchingAsync("refs/heads"))
            .Concat(await source.RefsMatchingAsync("refs/remotes"))
            .ToList();

        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var r in refs)
        {
            string shortName;
            if (r.StartsWith("refs/heads/", StringComparison.Ordinal))
            {
                shortName = r["refs/heads/".Length..];
            }
            else if (r.StartsWith("refs/remotes/", StringComparison.Ordinal))
            {
                var parts = r["refs/remotes/".Length..].Split('/', 2);
                if (parts.Length != 2 || parts[1] == "HEAD") continue;
                shortName = parts[1];
            }
            else continue;

            if (shortName == current) continue;
            if (!names.ContainsKey(shortName) || r.StartsWith("refs/heads/", StringComparison.Ordinal))
                names[shortName] = r;
        }

        if (names.Count == 0) return [];
        var specs = names.OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => $"+{kv.Value}:refs/heads/{BookVersions.ExperimentPrefix}{kv.Key}")
            .ToList();

        var args = new List<string> { "fetch", "--quiet", "--no-tags", source.DirectoryPath };
        args.AddRange(specs);
        await dest.RunAsync(args);
        return names.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
    }

    private static void CopyWorkingFiles(string sourceDir, IEnumerable<string>? relativeFiles, string destDir)
    {
        var files = relativeFiles?.ToList() ?? Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(sourceDir, f).Replace('\\', '/'))
            .Where(rel => !rel.StartsWith(".git/", StringComparison.OrdinalIgnoreCase) && !rel.EndsWith(".DS_Store", StringComparison.Ordinal))
            .ToList();

        foreach (var rel in files)
        {
            var src = Path.Combine(sourceDir, rel.Replace('/', Path.DirectorySeparatorChar));
            var dst = Path.Combine(destDir, rel.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(src))
            {
                if (File.Exists(dst)) File.Delete(dst);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            File.Copy(src, dst, overwrite: true);
        }
    }
}
