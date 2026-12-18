using System.ComponentModel;
using System.Runtime.CompilerServices;
using Zadur.App.Services;
using Zadur.Core.Books;
using Zadur.Core.Git;
using Zadur.Core.Model;
using Zadur.Core.Platform;
using Zadur.Core.Zip;

namespace Zadur.App.ViewModels;

public sealed record BookshelfCard(
    string Path,
    string Title,
    string Authors,
    string? CoverPath,
    bool Exists);

public sealed class AppViewModel : INotifyPropertyChanged
{
    public static AppViewModel Shared { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action<BookSession?>? SessionChanged;
    public event Action<string>? ErrorOccurred;
    public event Action<string>? ThemeChanged;

    public AppSettings Settings { get; }
    public DiagnosticsLog Diagnostics { get; } = new();

    public BookSession? Session { get; private set; }
    public string? BusyMessage { get; private set; }
    public bool IsBusy => BusyMessage is not null;

    public List<BookshelfCard> ShelfCards { get; private set; } = [];

    private AppViewModel()
    {
        Settings = AppSettings.Load();
        ServerTrust.Store = Settings;
        Signing.Current = Settings.SigningSetup;
        CoverFile.PlatformProcessor = new WindowsCoverProcessor();
        RefreshShelf();
    }

    public void RefreshShelf()
    {
        var cards = new List<BookshelfCard>();
        foreach (var path in Settings.RecentBooks)
        {
            var manifestPath = Path.Combine(path, Manifest.FileName);
            if (!Directory.Exists(path) || !File.Exists(manifestPath))
            {
                cards.Add(new BookshelfCard(
                    path,
                    Path.GetFileNameWithoutExtension(path),
                    "Nicht gefunden",
                    null,
                    Exists: false));
                continue;
            }

            try
            {
                var manifest = Manifest.Parse(File.ReadAllText(manifestPath));
                cards.Add(new BookshelfCard(
                    path,
                    manifest.Title,
                    string.Join(", ", manifest.Authors),
                    CoverFile.CoverPath(path, manifest),
                    Exists: true));
            }
            catch
            {
                cards.Add(new BookshelfCard(path, Path.GetFileNameWithoutExtension(path), "", null, Exists: true));
            }
        }

        ShelfCards = cards;
        Notify(nameof(ShelfCards));
    }

    public void SetBusy(string? message)
    {
        BusyMessage = message;
        Notify(nameof(BusyMessage));
        Notify(nameof(IsBusy));
    }

    public void RaiseError(string message)
    {
        Diagnostics.Record(message);
        ErrorOccurred?.Invoke(message);
    }

    public void SetTheme(string theme)
    {
        Settings.Theme = theme;
        Settings.Save();
        ThemeChanged?.Invoke(theme);
    }

    public async Task OpenBookAsync(string bookDir)
    {
        if (Tools.GitExecutable is null)
        {
            RaiseError("Git für Windows wurde nicht gefunden. Bitte installiere Git (https://git-scm.com/download/win) und starte Zadur neu.");
            return;
        }

        SetBusy($"Öffne „{Path.GetFileNameWithoutExtension(bookDir)}“ …");
        try
        {
            if (Session is not null)
                await CloseBookAsync();

            var session = await BookSession.OpenAsync(bookDir, Settings, Diagnostics);
            Session = session;
            Settings.RememberRecentBook(bookDir);
            RefreshShelf();
            Notify(nameof(Session));
            SessionChanged?.Invoke(session);
        }
        catch (Exception ex)
        {
            Diagnostics.Record(ex.ToString());
            RaiseError(ex.Message);
        }
        finally
        {
            SetBusy(null);
        }
    }

    public async Task CreateNewBookAsync(string destinationDir, string title, string author, string language = "de")
    {
        SetBusy("Lege neues Buch an …");
        try
        {
            await Book.CreateAsync(destinationDir, title, author, language);
            SetBusy(null);
            await OpenBookAsync(destinationDir);
        }
        catch (Exception ex)
        {
            SetBusy(null);
            RaiseError(ex.Message);
        }
    }

    public async Task<ImportReport?> ImportFolderAsync(string sourceFolder, string destinationDir)
    {
        SetBusy("Importiere Ordner …");
        try
        {
            var report = await Importer.ImportFolderAsync(sourceFolder, destinationDir);
            SetBusy(null);
            await OpenBookAsync(destinationDir);
            return report;
        }
        catch (Exception ex)
        {
            SetBusy(null);
            RaiseError(ex.Message);
            return null;
        }
    }

    public async Task CloneBookAsync(string url, string destinationDir, SshKey? key = null, ServerLogin? login = null)
    {
        SetBusy("Hole Buch vom Server …");
        try
        {
            await Book.CloneAsync(url, destinationDir, key, login);
            SetBusy(null);
            await OpenBookAsync(destinationDir);
        }
        catch (Exception ex)
        {
            SetBusy(null);
            RaiseError(ex.Message);
        }
    }

    public async Task RestoreBackupAsync(string zipPath, string destinationFolder)
    {
        SetBusy("Stelle Backup wieder her …");
        try
        {
            var restored = await Task.Run(() => BackupUtil.Restore(zipPath, destinationFolder));
            SetBusy(null);
            await OpenBookAsync(restored);
        }
        catch (Exception ex)
        {
            SetBusy(null);
            RaiseError(ex.Message);
        }
    }

    public async Task CreateAndOpenSampleBookAsync()
    {
        var baseDir = Settings.BooksFolder;
        Directory.CreateDirectory(baseDir);
        var target = Path.Combine(baseDir, $"{SampleBook.Title}{Book.FileExtension}");
        var n = 2;
        while (Directory.Exists(target))
            target = Path.Combine(baseDir, $"{SampleBook.Title} {n++}{Book.FileExtension}");

        SetBusy("Erstelle Beispielbuch …");
        try
        {
            await SampleBook.CreateAsync(target);
            SetBusy(null);
            await OpenBookAsync(target);
        }
        catch (Exception ex)
        {
            SetBusy(null);
            RaiseError(ex.Message);
        }
    }

    public async Task SaveAsAsync(string destinationDir, bool keepServer)
    {
        if (Session is null) return;
        SetBusy("Sichere Kopie …");
        try
        {
            await Session.PersistAsync();
            var copy = await Session.Book.CopyToAsync(destinationDir, keepServer);
            SetBusy(null);
            await OpenBookAsync(copy.DirectoryPath);
        }
        catch (Exception ex)
        {
            SetBusy(null);
            RaiseError(ex.Message);
        }
    }

    public async Task RenameStetToCreaAsync()
    {
        if (Session is null) return;
        var current = Session.Book.DirectoryPath;
        if (!current.EndsWith(Book.LegacyFileExtension, StringComparison.OrdinalIgnoreCase)) return;

        var target = current[..^Book.LegacyFileExtension.Length] + Book.FileExtension;
        if (Directory.Exists(target) || File.Exists(target))
        {
            RaiseError($"„{Path.GetFileName(target)}“ existiert bereits.");
            return;
        }

        SetBusy("Benenne Buch in .crea um …");
        try
        {
            await CloseBookAsync();
            Directory.Move(current, target);
            Settings.RemoveRecentBook(current);
            SetBusy(null);
            await OpenBookAsync(target);
        }
        catch (Exception ex)
        {
            SetBusy(null);
            RaiseError(ex.Message);
        }
    }

    public async Task MoveOpenBookAsync(string destinationParentFolder)
    {
        if (Session is null) return;
        var current = Session.Book.DirectoryPath;
        var target = Path.Combine(destinationParentFolder, Path.GetFileName(current));
        if (Directory.Exists(target))
        {
            RaiseError($"Im Zielordner existiert bereits „{Path.GetFileName(current)}“.");
            return;
        }

        SetBusy("Verschiebe Buch …");
        try
        {
            await CloseBookAsync();
            Directory.CreateDirectory(destinationParentFolder);
            Directory.Move(current, target);
            Settings.RemoveRecentBook(current);
            SetBusy(null);
            await OpenBookAsync(target);
        }
        catch (Exception ex)
        {
            SetBusy(null);
            RaiseError(ex.Message);
        }
    }

    public void SetShelfCover(string bookPath, string imagePath)
    {
        try
        {
            var book = new Book(bookPath);
            book.SetCover(imagePath);
            RefreshShelf();
        }
        catch (Exception ex)
        {
            RaiseError(ex.Message);
        }
    }

    public void RemoveShelfCover(string bookPath)
    {
        try
        {
            var book = new Book(bookPath);
            book.RemoveCover();
            RefreshShelf();
        }
        catch (Exception ex)
        {
            RaiseError(ex.Message);
        }
    }

    public async Task CloseBookAsync()
    {
        if (Session is null) return;
        var closing = Session;
        Session = null;
        Notify(nameof(Session));
        SessionChanged?.Invoke(null);
        await closing.CloseAsync();
        RefreshShelf();
    }

    private void Notify([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
