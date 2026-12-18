using System.Text;
using System.Text.Json;
using Zadur.Core.Crypto;
using Zadur.Core.Git;
using Zadur.Core.Model;
using Zadur.Core.Platform;

namespace Zadur.App.Services;

public sealed class AppSettings : IServerTrustStore
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private readonly object _lock = new();

    public string DeviceId { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string BooksFolder { get; set; } = AppPaths.DefaultBooksFolder;
    public List<string> RecentBooks { get; set; } = [];
    public List<string> TrustedServers { get; set; } = [];

    // Theme & Editor display preferences (local to this PC, never versioned)
    public string Theme { get; set; } = "system"; // "system" | "light" | "dark"
    public string EditorFont { get; set; } = "serif"; // "serif" | "sans" | "mono"
    public int EditorFontSize { get; set; } = 19;
    public double EditorLineHeight { get; set; } = 1.65;
    public int EditorColumnWidth { get; set; } = 36;
    public bool ShowComments { get; set; } = true;
    public bool FocusMode { get; set; } = false;
    public bool ShowWikiTerms { get; set; } = true;
    public bool CheckSpelling { get; set; } = true;

    public int DailyWordGoal { get; set; } = 500;
    public bool WelcomeShown { get; set; } = false;

    // Signing & Timestamps
    public SigningSetup? SigningSetup { get; set; }
    public bool TimestampsEnabled { get; set; } = true;
    public List<TimestampAuthority> TimestampAuthorities { get; set; } = [.. TimestampAuthority.Defaults];

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(AppPaths.SettingsFile))
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(AppPaths.SettingsFile, Encoding.UTF8));
                if (loaded is not null)
                {
                    if (string.IsNullOrWhiteSpace(loaded.DeviceId))
                        loaded.DeviceId = Guid.NewGuid().ToString("N")[..12];
                    if (loaded.TimestampAuthorities.Count == 0)
                        loaded.TimestampAuthorities = [.. TimestampAuthority.Defaults];
                    return loaded;
                }
            }
        }
        catch
        {
            // Corrupted settings fall back cleanly to defaults
        }
        return new AppSettings();
    }

    public void Save()
    {
        lock (_lock)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.AppDataFolder);
                var json = JsonSerializer.Serialize(this, JsonOpts);
                File.WriteAllText(AppPaths.SettingsFile, json + "\n", Utf8NoBom);
            }
            catch
            {
                // Ignore transient I/O errors
            }
        }
    }

    public void RememberRecentBook(string bookPath)
    {
        var full = Path.GetFullPath(bookPath).TrimEnd(Path.DirectorySeparatorChar);
        lock (_lock)
        {
            RecentBooks.RemoveAll(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase));
            RecentBooks.Insert(0, full);
            if (RecentBooks.Count > 12)
                RecentBooks.RemoveRange(12, RecentBooks.Count - 12);
        }
        Save();
    }

    public void RemoveRecentBook(string bookPath)
    {
        var full = Path.GetFullPath(bookPath).TrimEnd(Path.DirectorySeparatorChar);
        lock (_lock)
            RecentBooks.RemoveAll(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase));
        Save();
    }

    public bool IsTrusted(string address)
    {
        lock (_lock) return TrustedServers.Contains(address, StringComparer.Ordinal);
    }

    public void Trust(string address)
    {
        lock (_lock)
        {
            if (!TrustedServers.Contains(address, StringComparer.Ordinal))
                TrustedServers.Add(address);
        }
        Save();
    }
}

public sealed class LocalBookState
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public string? LastSceneId { get; set; }
    public bool KeepInSyncedFolder { get; set; }
    public bool KeepOldExtension { get; set; }
    public bool AutoBackup { get; set; } = true;
    public string BackupFolder { get; set; } = AppPaths.DefaultBackupsFolder;
    public int BackupKeep { get; set; } = 10;
    public DateTimeOffset? LastAutoBackup { get; set; }

    public static LocalBookState Load(string bookDir)
    {
        var primary = Path.Combine(bookDir, SceneFile.DeviceFolder, "zadur-state.json");
        var legacy = Path.Combine(bookDir, SceneFile.DeviceFolder, "state.json");
        var path = File.Exists(primary) ? primary : legacy;
        if (!File.Exists(path)) return new LocalBookState();
        try
        {
            return JsonSerializer.Deserialize<LocalBookState>(File.ReadAllText(path, Encoding.UTF8)) ?? new LocalBookState();
        }
        catch
        {
            return new LocalBookState();
        }
    }

    public void Save(string bookDir)
    {
        try
        {
            var dir = Path.Combine(bookDir, SceneFile.DeviceFolder);
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "zadur-state.json");
            File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOpts) + "\n", Utf8NoBom);
        }
        catch
        {
            // Ignore transient I/O errors
        }
    }
}
