using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Zadur.Core.Git;

namespace Zadur.Core.Platform;

public sealed record SyncLocationFinding(string Service, string Root);

public static class SyncLocation
{
    private const FileAttributes CloudRecallOnDataAccess = (FileAttributes)0x00400000;
    private const FileAttributes CloudUnpinned = (FileAttributes)0x00100000;
    private const FileAttributes CloudPinned = (FileAttributes)0x00080000;

    public static SyncLocationFinding? Detect(string path, string? homeOverride = null)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        var full = NormalizeDir(Path.GetFullPath(path));
        var home = NormalizeDir(homeOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

        // 1. Windows OneDrive environment variables
        foreach (var envName in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
        {
            var root = Environment.GetEnvironmentVariable(envName);
            if (!string.IsNullOrWhiteSpace(root) && IsUnder(full, NormalizeDir(root)))
                return new SyncLocationFinding("OneDrive", NormalizeDir(root));
        }

        // 2. Dropbox info.json (%LOCALAPPDATA%\Dropbox\info.json)
        foreach (var dropboxRoot in ReadDropboxRoots())
        {
            if (IsUnder(full, dropboxRoot))
                return new SyncLocationFinding("Dropbox", dropboxRoot);
        }

        // 3. Nextcloud / ownCloud Windows configs (%APPDATA%\Nextcloud\nextcloud.cfg)
        foreach (var ncRoot in ReadNextcloudRoots())
        {
            if (IsUnder(full, ncRoot))
                return new SyncLocationFinding("Nextcloud", ncRoot);
        }

        // 4. Standard Windows cloud folders under UserProfile
        var wellKnown = new (string Folder, string Service)[]
        {
            (Path.Combine(home, "OneDrive"), "OneDrive"),
            (Path.Combine(home, "Dropbox"), "Dropbox"),
            (Path.Combine(home, "iCloudDrive"), "iCloud Drive"),
            (Path.Combine(home, "Google Drive"), "Google Drive"),
            (Path.Combine(home, "Box"), "Box"),
        };
        foreach (var (root, service) in wellKnown)
        {
            if (IsUnder(full, NormalizeDir(root)))
                return new SyncLocationFinding(service, NormalizeDir(root));
        }

        // 5. Walk parent folders for sync client marker files (Nextcloud, Syncthing, Dropbox, Synology)
        var current = Directory.Exists(full) ? full : Path.GetDirectoryName(full);
        while (!string.IsNullOrEmpty(current))
        {
            var marker = DetectMarkerService(current);
            if (marker is not null)
                return new SyncLocationFinding(marker, current);

            var parent = Path.GetDirectoryName(current);
            if (string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                break;
            current = parent;
        }

        // 6. Windows Cloud Files API attributes (OneDrive / iCloud / Google Drive File Provider)
        try
        {
            if (Directory.Exists(full))
            {
                var attrs = File.GetAttributes(full);
                if ((attrs & (CloudRecallOnDataAccess | CloudUnpinned | CloudPinned)) != 0)
                    return new SyncLocationFinding("Cloud-Speicher", Path.GetDirectoryName(full) ?? full);
            }
        }
        catch { /* ignore */ }

        return null;
    }

    internal static string? DetectMarkerService(string folder)
    {
        try
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(folder))
            {
                var name = Path.GetFileName(entry);
                if ((name.StartsWith(".sync_", StringComparison.Ordinal) || name.StartsWith("._sync_", StringComparison.Ordinal)) &&
                    name.EndsWith(".db", StringComparison.OrdinalIgnoreCase))
                    return "Nextcloud";
                if (name.Equals(".owncloudsync.log", StringComparison.OrdinalIgnoreCase))
                    return "Nextcloud";
                if (name.Equals(".stfolder", StringComparison.OrdinalIgnoreCase))
                    return "Syncthing";
                if (name.Equals(".dropbox", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals(".dropbox.cache", StringComparison.OrdinalIgnoreCase))
                    return "Dropbox";
                if (name.Equals(".SynologyWorkingDirectory", StringComparison.OrdinalIgnoreCase))
                    return "Synology Drive";
            }
        }
        catch { /* inaccessible parent */ }
        return null;
    }

    private static IEnumerable<string> ReadNextcloudRoots()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var configs = new[]
        {
            Path.Combine(appData, "Nextcloud", "nextcloud.cfg"),
            Path.Combine(appData, "ownCloud", "owncloud.cfg"),
        };

        var results = new List<string>();
        foreach (var cfg in configs)
        {
            if (!File.Exists(cfg)) continue;
            try
            {
                foreach (var line in File.ReadLines(cfg, Encoding.UTF8))
                {
                    var idx = line.IndexOf("localPath=", StringComparison.Ordinal);
                    if (idx < 0) continue;
                    var val = line[(idx + "localPath=".Length)..].Trim();
                    if (!string.IsNullOrEmpty(val))
                        results.Add(NormalizeDir(val));
                }
            }
            catch { /* ignore */ }
        }
        return results;
    }

    private static IEnumerable<string> ReadDropboxRoots()
    {
        var results = new List<string>();
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var infoPath = Path.Combine(local, "Dropbox", "info.json");
        if (!File.Exists(infoPath)) return results;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(infoPath, Encoding.UTF8));
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.Object &&
                    prop.Value.TryGetProperty("path", out var p) &&
                    p.GetString() is { Length: > 0 } str)
                {
                    results.Add(NormalizeDir(str));
                }
            }
        }
        catch { /* ignore */ }
        return results;
    }

    private static string NormalizeDir(string p) =>
        p.Replace('/', Path.DirectorySeparatorChar).TrimEnd(Path.DirectorySeparatorChar);

    private static bool IsUnder(string candidate, string root)
    {
        if (string.IsNullOrEmpty(root)) return false;
        if (string.Equals(candidate, root, StringComparison.OrdinalIgnoreCase)) return true;
        return candidate.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}

public sealed record HealthReport(List<string> ConflictCopies, string? IntegrityProblem)
{
    public bool IsHealthy => ConflictCopies.Count == 0 && IntegrityProblem is null;
}

public static class HealthCheck
{
    public static async Task<HealthReport> RunAsync(string bookDir, GitClient git)
    {
        var conflicts = FindConflictCopies(bookDir);
        var integrity = await git.IntegrityProblemAsync();
        return new HealthReport(conflicts, integrity);
    }

    public static List<string> FindConflictCopies(string rootDir)
    {
        var found = new List<string>();
        var fullRoot = Path.GetFullPath(rootDir).TrimEnd(Path.DirectorySeparatorChar);

        void Walk(string dir)
        {
            IEnumerable<string> files;
            IEnumerable<string> dirs;
            try
            {
                files = Directory.EnumerateFiles(dir);
                dirs = Directory.EnumerateDirectories(dir);
            }
            catch { return; }

            var fileSet = files.Select(Path.GetFileName).Where(n => n is not null).ToHashSet(StringComparer.OrdinalIgnoreCase)!;
            foreach (var file in files)
            {
                var name = Path.GetFileName(file);
                if (IsConflictName(name, orig => fileSet.Contains(orig)))
                {
                    var rel = Path.GetRelativePath(fullRoot, file).Replace('\\', '/');
                    found.Add(rel);
                }
            }

            foreach (var sub in dirs)
            {
                var rel = Path.GetRelativePath(fullRoot, sub).Replace('\\', '/');
                if (rel.Equals(".git/objects", StringComparison.OrdinalIgnoreCase))
                    continue;
                Walk(sub);
            }
        }

        Walk(fullRoot);
        found.Sort(StringComparer.Ordinal);
        return found;
    }

    public static bool IsConflictName(string name, Func<string, bool> siblingExists)
    {
        var lower = name.ToLowerInvariant();
        if (lower.Contains("conflicted copy", StringComparison.Ordinal) ||
            lower.Contains("konfliktkopie", StringComparison.Ordinal) ||
            lower.Contains(".sync-conflict-", StringComparison.Ordinal) ||
            lower.Contains("(case conflict", StringComparison.Ordinal))
        {
            return true;
        }

        // Duplicate copy pattern: "name 2.md" next to "name.md"
        var ext = Path.GetExtension(name);
        var stem = Path.GetFileNameWithoutExtension(name);
        var m = Regex.Match(stem, @"^(.+) (\d+)$");
        if (m.Success)
        {
            var original = m.Groups[1].Value + ext;
            return siblingExists(original);
        }

        return false;
    }
}
