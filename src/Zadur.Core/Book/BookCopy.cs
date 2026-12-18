using Zadur.Core.Git;
using Zadur.Core.Platform;
using Zadur.Core.Zip;

namespace Zadur.Core.Books;

public sealed class CopyException(string message) : Exception(message);

public sealed partial class Book
{
    public const string CopyServerExplanation =
        "Eingeschaltet bleibt die Kopie mit demselben Server verbunden und gleicht sich wie ein zweiter PC ab. " +
        "Ausgeschaltet entsteht ein eigenständiges Buch ohne Serververbindung.";

    public static bool IsInsideItself(string sourceDir, string destinationDir)
    {
        var src = Path.GetFullPath(sourceDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var dst = Path.GetFullPath(destinationDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return dst.StartsWith(src, StringComparison.OrdinalIgnoreCase);
    }

    public static bool HasGitLocks(string bookDir)
    {
        var gitDir = Path.Combine(bookDir, ".git");
        if (!Directory.Exists(gitDir)) return false;

        foreach (var name in new[] { "index.lock", "HEAD.lock", "config.lock", "packed-refs.lock", "shallow.lock" })
        {
            if (File.Exists(Path.Combine(gitDir, name)))
                return true;
        }

        var refsDir = Path.Combine(gitDir, "refs");
        if (Directory.Exists(refsDir))
        {
            try
            {
                if (Directory.EnumerateFiles(refsDir, "*.lock", SearchOption.AllDirectories).Any())
                    return true;
            }
            catch { /* ignore */ }
        }
        return false;
    }

    public void CheckCopyDestination(string destinationDir)
    {
        if (IsInsideItself(DirectoryPath, destinationDir))
            throw new CopyException("Ein Buch kann nicht in sich selbst hinein gesichert werden.");
        if (Directory.Exists(destinationDir) || File.Exists(destinationDir))
            throw new BookException($"„{Path.GetFileName(destinationDir)}“ existiert bereits.");
    }

    public async Task<Book> CopyToAsync(string destinationDir, bool keepServer = true)
    {
        CheckCopyDestination(destinationDir);

        // Wait briefly for any transient git lock to clear (up to 5s)
        for (var i = 0; i < 50 && HasGitLocks(DirectoryPath); i++)
            await Task.Delay(100);

        if (HasGitLocks(DirectoryPath))
            throw new CopyException("Das Buch wird gerade noch von Git bearbeitet. Bitte kurz warten und erneut versuchen.");

        var fullDest = Path.GetFullPath(destinationDir).TrimEnd(Path.DirectorySeparatorChar);
        var parent = Path.GetDirectoryName(fullDest)!;
        Directory.CreateDirectory(parent);
        var staging = Path.Combine(parent, $".{Path.GetFileName(fullDest)}.zadur-{Guid.NewGuid():N}");

        try
        {
            BackupUtil.CopyDirectory(DirectoryPath, staging);
            var stagedGit = new GitClient(staging, isRepositoryRoot: true);
            if (await stagedGit.IntegrityProblemAsync() is { } problem)
                throw new CopyException($"Die Kopie war nicht vollständig: {problem}");

            var stagedBook = new Book(staging);
            if (!keepServer)
            {
                await stagedBook.DisconnectAsync();
                await stagedBook.ForgetZadurKeyAsync();
            }

            Directory.Move(staging, fullDest);
            WindowsShell.MarkBookFolder(fullDest);
            return new Book(fullDest);
        }
        catch
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); } catch { /* ignore */ }
            throw;
        }
    }
}
