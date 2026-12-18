using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using Zadur.Core.Model;

namespace Zadur.Core.Zip;

public sealed class BackupException(string message) : Exception(message);

public sealed record BackupInfo(string Path, DateTime Date, long Size)
{
    public string Id => Path;
    public string FileName => System.IO.Path.GetFileName(Path);
}

public static class BackupUtil
{
    public static readonly TimeSpan AutomaticInterval = TimeSpan.FromHours(20);
    public const string Suffix = ".crea.zip";
    public const string LegacySuffix = ".stet.zip";
    public static readonly HashSet<string> BookExtensions = new(StringComparer.OrdinalIgnoreCase) { ".crea", ".stet" };

    public const string Explanation =
        "Ein Backup ist eine einzelne ZIP-Datei mit dem gesamten Buch: Verlauf, Experimente, Meilensteine, " +
        "Notizen, Feedback und Anhänge. Eine einzelne Datei kann sicher in OneDrive, Nextcloud, Dropbox oder auf einer externen Festplatte liegen.";

    private static readonly char[] InvalidFileChars = ['/', '\\', ':', '*', '?', '"', '<', '>', '|'];

    public static string FileName(string title, string bookDir, DateTime? date = null)
    {
        var when = (date ?? DateTime.Now).ToString("yyyy-MM-dd HHmm", CultureInfo.InvariantCulture);
        var safeTitle = SanitizeName(title);
        var folderStem = Path.GetFileNameWithoutExtension(bookDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var prefix = IsNamedLike(folderStem, title) ? safeTitle : $"{safeTitle} ({SanitizeName(folderStem)})";
        return $"{prefix} – Backup {when}{Suffix}";
    }

    public static string FreeFile(string backupFolder, string title, string bookDir, DateTime? date = null)
    {
        var name = FileName(title, bookDir, date);
        var candidate = Path.Combine(backupFolder, name);
        if (!File.Exists(candidate))
            return candidate;

        var stem = name[..^Suffix.Length];
        var n = 2;
        while (true)
        {
            var next = Path.Combine(backupFolder, $"{stem} ({n}){Suffix}");
            if (!File.Exists(next))
                return next;
            n++;
        }
    }

    public static List<BackupInfo> List(string backupFolder, string title, string bookDir)
    {
        if (!Directory.Exists(backupFolder))
            return [];

        var safeTitle = SanitizeName(title);
        var folderStem = Path.GetFileNameWithoutExtension(bookDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var plainPrefix = $"{safeTitle} – Backup ";
        var specificPrefix = IsNamedLike(folderStem, title) ? plainPrefix : $"{safeTitle} ({SanitizeName(folderStem)}) – Backup ";

        var results = new List<BackupInfo>();
        foreach (var file in Directory.EnumerateFiles(backupFolder))
        {
            var name = Path.GetFileName(file);
            var isCrea = name.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase);
            var isStet = name.EndsWith(LegacySuffix, StringComparison.OrdinalIgnoreCase);
            if (!isCrea && !isStet) continue;

            var matched = false;
            if (name.StartsWith(specificPrefix, StringComparison.OrdinalIgnoreCase))
            {
                matched = true;
            }
            else if (name.StartsWith(plainPrefix, StringComparison.OrdinalIgnoreCase))
            {
                // Disambiguate same-title books by peeking root folder name inside ZIP
                var innerRoot = ZipCheck.PeekRootFolderName(file);
                if (innerRoot is not null)
                {
                    var innerStem = StripBookExtension(innerRoot);
                    matched = string.Equals(innerStem, folderStem, StringComparison.OrdinalIgnoreCase);
                }
                else
                {
                    matched = string.Equals(plainPrefix, specificPrefix, StringComparison.OrdinalIgnoreCase);
                }
            }

            if (!matched) continue;

            var info = new FileInfo(file);
            var parsedDate = ParseBackupDate(name) ?? info.CreationTime;
            results.Add(new BackupInfo(file, parsedDate, info.Length));
        }

        return results
            .OrderByDescending(b => b.Date)
            .ThenByDescending(b => b.FileName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static void Rotate(string backupFolder, string title, string bookDir, int keep)
    {
        var keepCount = Math.Max(1, keep);
        var list = List(backupFolder, title, bookDir);
        foreach (var old in list.Skip(keepCount))
        {
            try { File.Delete(old.Path); } catch { /* ignore */ }
        }
    }

    public static void Create(string bookDir, string destinationZip)
    {
        var fullBook = Path.GetFullPath(bookDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var rootName = Path.GetFileName(fullBook);
        var tempDir = Path.Combine(Path.GetTempPath(), $"zadur-backup-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var tempZip = Path.Combine(tempDir, "backup.zip");
            PackFolder(fullBook, rootName, tempZip, excludeRelative: rel =>
                rel == SceneFile.DeviceFolder ||
                rel.StartsWith(SceneFile.DeviceFolder + "/", StringComparison.Ordinal) ||
                rel.EndsWith("/.DS_Store", StringComparison.Ordinal) ||
                rel == ".DS_Store" ||
                rel.EndsWith("/desktop.ini", StringComparison.OrdinalIgnoreCase) ||
                rel.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase));

            Verify(tempZip);

            var destDir = Path.GetDirectoryName(destinationZip);
            if (!string.IsNullOrEmpty(destDir))
                Directory.CreateDirectory(destDir);
            File.Move(tempZip, destinationZip, overwrite: true);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { /* ignore */ }
        }
    }

    public static void Verify(string zipPath)
    {
        try
        {
            ZipCheck.Check(zipPath);
            var entries = ZipCheck.ReadEntries(zipPath);

            // Verify dual-header consistency (LFH name & method match Central Directory)
            using (var fs = File.OpenRead(zipPath))
            {
                var lfh = new byte[30];
                foreach (var e in entries)
                {
                    if ((long)e.LocalHeaderOffset + 30 > fs.Length)
                        throw new BackupException($"Das Backup „{Path.GetFileName(zipPath)}“ ist beschädigt.");
                    fs.Position = (long)e.LocalHeaderOffset;
                    fs.ReadExactly(lfh);
                    if (BinaryPrimitives.ReadUInt32LittleEndian(lfh.AsSpan(0, 4)) != 0x04034B50)
                        throw new BackupException($"Das Backup „{Path.GetFileName(zipPath)}“ ist beschädigt.");
                    var localMethod = BinaryPrimitives.ReadUInt16LittleEndian(lfh.AsSpan(8, 2));
                    var localNameLen = BinaryPrimitives.ReadUInt16LittleEndian(lfh.AsSpan(26, 2));
                    if (localMethod != e.Method || localNameLen != e.NameBytes.Length)
                        throw new BackupException($"Das Backup „{Path.GetFileName(zipPath)}“ ist beschädigt.");
                    var localName = new byte[localNameLen];
                    fs.ReadExactly(localName);
                    if (!localName.AsSpan().SequenceEqual(e.NameBytes))
                        throw new BackupException($"Das Backup „{Path.GetFileName(zipPath)}“ ist beschädigt.");
                }
            }

            // Read through every entry stream to verify CRC-32 and exact uncompressed length
            using var archive = ZipFile.OpenRead(zipPath);
            var buf = new byte[65536];
            foreach (var entry in archive.Entries)
            {
                using var stream = entry.Open();
                long total = 0;
                int read;
                while ((read = stream.Read(buf, 0, buf.Length)) > 0)
                {
                    total += read;
                    if (total > entry.Length)
                        throw new BackupException($"Das Backup „{Path.GetFileName(zipPath)}“ ist beschädigt.");
                }
                if (total != entry.Length)
                    throw new BackupException($"Das Backup „{Path.GetFileName(zipPath)}“ ist beschädigt.");
            }
        }
        catch (BackupException)
        {
            throw;
        }
        catch (ZipCheckException ex)
        {
            throw new BackupException(ex.Message);
        }
        catch
        {
            throw new BackupException($"Das Backup „{Path.GetFileName(zipPath)}“ ist beschädigt.");
        }
    }

    public static string Restore(string zipPath, string destinationParentFolder)
    {
        Verify(zipPath);
        Directory.CreateDirectory(destinationParentFolder);

        var tempDir = Path.Combine(Path.GetTempPath(), $"zadur-restore-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            ExtractSafe(zipPath, tempDir);

            // Locate the unpacked .crea or .stet book folder
            string? bookSource = null;
            if (File.Exists(Path.Combine(tempDir, Manifest.FileName)))
            {
                bookSource = tempDir;
            }
            else
            {
                foreach (var dir in Directory.EnumerateDirectories(tempDir))
                {
                    if (File.Exists(Path.Combine(dir, Manifest.FileName)))
                    {
                        bookSource = dir;
                        break;
                    }
                }
            }

            if (bookSource is null)
                throw new BackupException($"In „{Path.GetFileName(zipPath)}“ liegt kein Zadur-Buch.");

            var origName = bookSource == tempDir
                ? StripZipSuffix(Path.GetFileName(zipPath)) + ".crea"
                : Path.GetFileName(bookSource);

            var target = Path.Combine(destinationParentFolder, origName);
            if (Directory.Exists(target) || File.Exists(target))
            {
                var ext = Path.GetExtension(origName);
                var stem = Path.GetFileNameWithoutExtension(origName);
                target = Path.Combine(destinationParentFolder, $"{stem} (wiederhergestellt){ext}");
                var n = 2;
                while (Directory.Exists(target) || File.Exists(target))
                {
                    target = Path.Combine(destinationParentFolder, $"{stem} (wiederhergestellt {n}){ext}");
                    n++;
                }
            }

            if (bookSource == tempDir)
            {
                CopyDirectory(tempDir, target);
            }
            else
            {
                MoveOrCopyDirectory(bookSource, target);
            }

            return target;
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { /* ignore */ }
        }
    }

    public static void PackFolder(string sourceDir, string rootNameInZip, string zipPath, Func<string, bool>? excludeRelative = null)
    {
        using var fs = new FileStream(zipPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false, entryNameEncoding: Encoding.UTF8);

        var baseFull = Path.GetFullPath(sourceDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var files = Directory.EnumerateFiles(baseFull, "*", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.Ordinal);

        foreach (var file in files)
        {
            var fi = new FileInfo(file);
            // Skip symlinks / reparse points
            if (fi.Attributes.HasFlag(FileAttributes.ReparsePoint))
                continue;

            var rel = Path.GetRelativePath(baseFull, file).Replace('\\', '/');
            if (excludeRelative is not null && excludeRelative(rel))
                continue;

            var entryName = string.IsNullOrEmpty(rootNameInZip) ? rel : $"{rootNameInZip}/{rel}";
            // Don't recompress already-compressed git objects or tiny/huge files
            var level = rel.StartsWith(".git/objects/", StringComparison.Ordinal) || fi.Length <= 32 || fi.Length >= 32L * 1024 * 1024
                ? CompressionLevel.NoCompression
                : CompressionLevel.Optimal;

            var entry = archive.CreateEntry(entryName, level);
            entry.LastWriteTime = fi.LastWriteTime;
            using var src = File.OpenRead(file);
            using var dst = entry.Open();
            src.CopyTo(dst);
        }
    }

    public static void ExtractSafe(string zipPath, string destinationDir)
    {
        ZipCheck.Check(zipPath);
        var fullDest = Path.GetFullPath(destinationDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            if (entry.FullName.EndsWith('/'))
            {
                var dirPath = Path.GetFullPath(Path.Combine(fullDest, entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
                if (!dirPath.StartsWith(fullDest, StringComparison.OrdinalIgnoreCase))
                    throw new BackupException($"Unsicherer Pfad im Archiv: „{entry.FullName}“.");
                Directory.CreateDirectory(dirPath);
                continue;
            }

            if (!seen.Add(entry.FullName))
                throw new BackupException($"Doppelter Eintrag im Archiv: „{entry.FullName}“.");

            var outPath = Path.GetFullPath(Path.Combine(fullDest, entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
            if (!outPath.StartsWith(fullDest, StringComparison.OrdinalIgnoreCase))
                throw new BackupException($"Unsicherer Pfad im Archiv: „{entry.FullName}“.");

            Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
            using var src = entry.Open();
            using var dst = new FileStream(outPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            src.CopyTo(dst);
        }
    }

    private static string SanitizeName(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name.Trim())
            sb.Append(Array.IndexOf(InvalidFileChars, ch) >= 0 || char.IsControl(ch) ? '-' : ch);
        var result = sb.ToString().Trim();
        return string.IsNullOrEmpty(result) ? "Buch" : result;
    }

    private static bool IsNamedLike(string folderStem, string title)
    {
        static string Key(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
        return Key(folderStem) == Key(title);
    }

    private static string StripBookExtension(string name)
    {
        foreach (var ext in BookExtensions)
        {
            if (name.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                return name[..^ext.Length];
        }
        return name;
    }

    private static string StripZipSuffix(string name)
    {
        if (name.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase)) return name[..^Suffix.Length];
        if (name.EndsWith(LegacySuffix, StringComparison.OrdinalIgnoreCase)) return name[..^LegacySuffix.Length];
        if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) return name[..^4];
        return name;
    }

    private static DateTime? ParseBackupDate(string fileName)
    {
        var marker = " – Backup ";
        var idx = fileName.LastIndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;
        var rest = fileName[(idx + marker.Length)..];
        if (rest.Length < 15) return null;
        var stamp = rest[..15];
        return DateTime.TryParseExact(stamp, "yyyy-MM-dd HHmm", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dt)
            ? dt
            : null;
    }

    private static void MoveOrCopyDirectory(string source, string dest)
    {
        try
        {
            Directory.Move(source, dest);
        }
        catch (IOException)
        {
            CopyDirectory(source, dest);
        }
    }

    public static void CopyDirectory(string source, string dest)
    {
        Directory.CreateDirectory(dest);
        foreach (var file in Directory.EnumerateFiles(source))
            File.Copy(file, Path.Combine(dest, Path.GetFileName(file)), overwrite: true);
        foreach (var dir in Directory.EnumerateDirectories(source))
            CopyDirectory(dir, Path.Combine(dest, Path.GetFileName(dir)));
    }
}
