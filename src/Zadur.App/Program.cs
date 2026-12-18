using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Zadur.App.Services;
using Zadur.Core.Books;
using Zadur.Core.Crypto;
using Zadur.Core.Model;
using Zadur.Core.Platform;
using Zadur.Core.Zip;

namespace Zadur.App;

public static class Program
{
    public static string? InitialBookPath { get; private set; }

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0 && string.Equals(args[0], "--selftest", StringComparison.OrdinalIgnoreCase))
        {
            AttachParentConsoleIfAvailable();
            return RunSelfTestAsync().GetAwaiter().GetResult();
        }

        if (args.Length >= 3 && string.Equals(args[0], "--preview-html", StringComparison.OrdinalIgnoreCase))
        {
            AttachParentConsoleIfAvailable();
            return RunPreviewHtmlAsync(args[1], args[2]).GetAwaiter().GetResult();
        }

        if (args.Length > 0 && !args[0].StartsWith('-'))
        {
            var candidate = Path.GetFullPath(args[0]);
            if (Directory.Exists(candidate) && File.Exists(Path.Combine(candidate, Manifest.FileName)))
                InitialBookPath = candidate;
            else if (File.Exists(candidate) && string.Equals(Path.GetFileName(candidate), Manifest.FileName, StringComparison.OrdinalIgnoreCase))
                InitialBookPath = Path.GetDirectoryName(candidate);
        }

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(p =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });
        return 0;
    }

    private static async Task<int> RunSelfTestAsync()
    {
        var results = new Dictionary<string, object?>();
        var tempRoot = Path.Combine(Path.GetTempPath(), $"zadur-selftest-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        var ok = true;

        try
        {
            results["platform"] = $"Windows {Environment.OSVersion.Version}";
            results["git"] = Tools.GitExecutable ?? "(nicht gefunden)";
            results["bundledGit"] = Tools.IsUsingBundledGit;
            results["askpass"] = Tools.AskpassExecutable ?? "(nicht gefunden)";
            results["editorBundle"] = File.Exists(Path.Combine(AppContext.BaseDirectory, "editor", "index.html"));

            if (Tools.GitExecutable is null)
                throw new InvalidOperationException("git.exe wurde nicht gefunden.");

            // 1. Sample book creation + structure + wiki + timeline + milestones + experiments
            var bookDir = Path.Combine(tempRoot, "Ein Sommer am See.crea");
            var book = await SampleBook.CreateAsync(bookDir);
            results["sampleBookTitle"] = book.Manifest.Title;
            results["chapters"] = book.Manifest.Chapters.Count;
            results["scenes"] = book.Manifest.SceneIds.Count;
            results["wikiEntries"] = book.Wiki.Entries().Count;
            results["notes"] = book.Notes().Count;
            results["timelineFlashbacks"] = book.Timeline().Count(t => t.IsFlashback);

            // 2. Save version + snapshot + scene history + stats
            var sid = book.Manifest.SceneIds[0];
            var scene = book.ReadScene(sid);
            scene.Body += "\nEin zusätzlicher Satz im Selbsttest.\n";
            book.WriteScene(scene);
            var save = await book.SaveVersionAsync(activeMinutes: 3);
            results["savedCommit"] = save?.Commit;

            scene.Body += "Und ein Schnappschuss-Satz.\n";
            book.WriteScene(scene);
            var snap = await book.SnapshotAsync("selftest-win");
            results["snapshotCommit"] = snap;

            var history = await book.HistoryOfSceneAsync(sid, "selftest-win");
            results["historyCount"] = history.Count;

            // 3. Windows Spell Checker check
            using (var spell = new WindowsSpellChecker("de"))
            {
                results["windowsSpellCheckerAvailable"] = spell.IsAvailable;
                results["spellLanguage"] = spell.Language;
            }

            // 4. Backup create, verify, restore
            var backupDir = Path.Combine(tempRoot, "Backups");
            Directory.CreateDirectory(backupDir);
            var zipPath = BackupUtil.FreeFile(backupDir, book.Manifest.Title, book.DirectoryPath);
            BackupUtil.Create(book.DirectoryPath, zipPath);
            BackupUtil.Verify(zipPath);
            var restoredDir = BackupUtil.Restore(zipPath, Path.Combine(tempRoot, "Restored"));
            var restored = new Book(restoredDir);
            results["backupRoundTripOk"] = restored.Manifest.Title == book.Manifest.Title;

            // 5. Export Markdown
            var mdOut = Path.Combine(tempRoot, "export.md");
            var exportRes = await Exporter.ExportAsync(book, new ExportOptions(ExportFormat.Markdown, ExportQuotes.Guillemets), mdOut);
            results["exportMarkdownBytes"] = new FileInfo(mdOut).Length;
            results["exportTag"] = exportRes.Tag;

            // 6. Proof bundle creation (Beleg + Buch + LIESMICH.txt)
            var proofDir = Path.Combine(tempRoot, "Nachweis");
            await Proof.WriteVersionAsync(
                save!.Commit,
                new Proof.Source(book.Manifest.Title, book.Manifest.Authors, book.Stamps),
                [],
                null,
                null,
                proofDir);
            results["proofFiles"] = Directory.EnumerateFiles(proofDir).Select(Path.GetFileName).OrderBy(x => x).ToList();

            // 7. BookSession.OpenAsync full ViewModel check
            var settings = new AppSettings();
            var diag = new DiagnosticsLog();
            using (var session = await ViewModels.BookSession.OpenAsync(bookDir, settings, diag))
            {
                results["sessionBranch"] = session.BranchName;
                results["sessionScene"] = session.SelectedSceneId;
                results["sessionTotalWords"] = session.TotalBookWords;
                results["sessionWikiCount"] = session.WikiEntries.Count;
            }

            results["status"] = "ok";
        }
        catch (Exception ex)
        {
            ok = false;
            results["status"] = "error";
            results["error"] = ex.Message;
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }

        var json = JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true });
        Console.OutputEncoding = Encoding.UTF8;
        Console.WriteLine(json);
        return ok ? 0 : 1;
    }

    private static async Task<int> RunPreviewHtmlAsync(string bookPath, string outHtmlPath)
    {
        try
        {
            var book = new Book(Path.GetFullPath(bookPath));
            var fullOut = Path.GetFullPath(outHtmlPath);
            var dir = Path.GetDirectoryName(fullOut);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var stamp = new ExportStamp(await book.Git.HeadCommitAsync() ?? "", DateTimeOffset.Now, "Vorschau", book.TotalWords());
            var md = CombinedMarkdown.Build(book, new ExportOptions(ExportFormat.Markdown, ExportQuotesExtensions.FromQuoteStyle(book.Manifest.EffectiveQuoteStyle)), stamp);
            var escapedTitle = System.Net.WebUtility.HtmlEncode(book.Manifest.Title);
            var escapedBody = System.Net.WebUtility.HtmlEncode(md);
            var html = $"<!doctype html><html lang=\"{book.Manifest.Language}\"><head><meta charset=\"utf-8\"><title>{escapedTitle}</title>" +
                       "<style>body{font-family:'Sitka Text',Georgia,serif;max-width:40em;margin:3rem auto;padding:0 1.5rem;line-height:1.65;background:#fcf2e5;color:#201b16;white-space:pre-wrap;}</style>" +
                       $"</head><body>{escapedBody}</body></html>\n";
            await File.WriteAllTextAsync(fullOut, html, new UTF8Encoding(false));
            Console.WriteLine($"HTML-Vorschau geschrieben: {fullOut}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Fehler: {ex.Message}");
            return 1;
        }
    }

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);

    private static void AttachParentConsoleIfAvailable()
    {
        try
        {
            // When stdout isn't redirected, attach to parent console so PowerShell/CMD sees output
            if (!Console.IsOutputRedirected)
                AttachConsole(-1);
        }
        catch { /* ignore */ }
    }
}
