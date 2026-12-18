using System.Text;
using Zadur.Core.Platform;

namespace Zadur.Core.Git;

public sealed class RepositoryGuardException(string message) : Exception(message);

public static class RepositoryGuard
{
    public static Action<string, List<string>>? OnRemoved { get; set; }

    private static readonly object LockObj = new();
    private static readonly Dictionary<string, byte[]> Checked = new(StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> HarmlessCoreKeys = new(StringComparer.Ordinal)
    {
        "filemode", "logallrefupdates", "ignorecase", "precomposeunicode", "symlinks",
        "protecthfs", "protectntfs", "autocrlf", "eol", "safecrlf", "quotepath",
        "abbrev", "compression", "loosecompression", "bigfilethreshold", "trustctime",
        "checkstat", "untrackedcache", "commitgraph", "preloadindex"
    };

    private static readonly HashSet<string> HarmlessExtensions = new(StringComparer.Ordinal)
    {
        "objectformat", "refstorage", "compatobjectformat", "noop", "preciousobjects"
    };

    private static readonly HashSet<string> HarmlessRemoteKeys = new(StringComparer.Ordinal)
    {
        "url", "fetch", "prune", "tagopt"
    };

    private static readonly HashSet<string> HarmlessBranchKeys = new(StringComparer.Ordinal)
    {
        "description", "remote", "merge", "rebase"
    };

    private sealed record Setting(string Key, string? Value)
    {
        public string Section
        {
            get
            {
                var dot = Key.IndexOf('.');
                return (dot < 0 ? Key : Key[..dot]).ToLowerInvariant();
            }
        }

        public string Name
        {
            get
            {
                var dot = Key.LastIndexOf('.');
                return (dot < 0 ? string.Empty : Key[(dot + 1)..]).ToLowerInvariant();
            }
        }

        public string? Subsection
        {
            get
            {
                var first = Key.IndexOf('.');
                var last = Key.LastIndexOf('.');
                return first >= 0 && last > first ? Key[(first + 1)..last] : null;
            }
        }
    }

    public static void Secure(string bookDir)
    {
        var gitDir = Path.Combine(bookDir, ".git");
        if (!Directory.Exists(gitDir) && !File.Exists(gitDir))
            return; // no history yet

        var bookName = Path.GetFileName(bookDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

        // Refuse .git pointer files, symlinks, or commondir redirects
        if (!Directory.Exists(gitDir) ||
            new DirectoryInfo(gitDir).Attributes.HasFlag(FileAttributes.ReparsePoint) ||
            File.Exists(Path.Combine(gitDir, "commondir")) ||
            Directory.Exists(Path.Combine(gitDir, "commondir")))
        {
            throw new RepositoryGuardException(
                $"Der Verlauf von „{bookName}“ liegt nicht im Buch selbst, sondern verweist auf einen anderen Ordner. So ein Buch öffnet Zadur nicht.");
        }

        var configFile = Path.Combine(gitDir, "config");
        if (!File.Exists(configFile))
            return;

        if (new FileInfo(configFile).Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            throw new RepositoryGuardException(
                $"Der Verlauf von „{bookName}“ liegt nicht im Buch selbst, sondern verweist auf einen anderen Ordner. So ein Buch öffnet Zadur nicht.");
        }

        lock (LockObj)
        {
            byte[] data;
            try { data = File.ReadAllBytes(configFile); }
            catch { throw new RepositoryGuardException($"Die Git-Einstellungen von „{bookName}“ lassen sich nicht lesen."); }

            if (Checked.TryGetValue(gitDir, out var prev) && prev.AsSpan().SequenceEqual(data))
                return;

            var settings = ListConfig(configFile)
                ?? throw new RepositoryGuardException($"Die Git-Einstellungen von „{bookName}“ lassen sich nicht lesen.");

            var kept = settings.Where(IsHarmless).ToList();
            if (kept.Count == settings.Count)
            {
                Checked[gitDir] = data;
                return;
            }

            var cleanBytes = new UTF8Encoding(false).GetBytes(RenderConfig(kept));

            var backup = Path.Combine(gitDir, "config.entfernt");
            var n = 2;
            while (File.Exists(backup))
            {
                backup = Path.Combine(gitDir, $"config.entfernt-{n}");
                n++;
            }

            File.WriteAllBytes(backup, data);
            var tmp = Path.Combine(gitDir, $".config.zadur-{Guid.NewGuid():N}");
            File.WriteAllBytes(tmp, cleanBytes);
            File.Move(tmp, configFile, overwrite: true);

            var verified = ListConfig(configFile);
            if (verified is null || !verified.SequenceEqual(kept))
                throw new RepositoryGuardException($"Die Git-Einstellungen von „{bookName}“ lassen sich nicht lesen.");

            Checked[gitDir] = cleanBytes;

            var removed = settings.Where(s => !IsHarmless(s)).Select(s => s.Key).Distinct(StringComparer.Ordinal).ToList();
            OnRemoved?.Invoke(bookDir, removed);
        }
    }

    private static bool IsHarmless(Setting s)
    {
        var value = (s.Value ?? "true").ToLowerInvariant();
        var sec = s.Section;
        var sub = s.Subsection;
        var name = s.Name;

        if (sub is null)
        {
            return sec switch
            {
                "core" when name == "repositoryformatversion" => value is "0" or "1",
                "core" when name == "bare" => value is "false" or "no" or "off" or "0",
                "core" when name == "sshcommand" => SshKey.IsOwnCommand(s.Value ?? string.Empty),
                "core" => HarmlessCoreKeys.Contains(name),
                "extensions" => HarmlessExtensions.Contains(name),
                "user" or "author" or "committer" => name is "name" or "email",
                "stet" or "zadur" => true,
                "push" => name is "default" or "autosetupremote" or "followtags",
                "pull" => name is "rebase" or "ff",
                "merge" => name is "conflictstyle" or "ff",
                "rerere" => name is "enabled" or "autoupdate",
                "diff" => name is "algorithm" or "renames" or "mnemonicprefix" or "colormoved",
                "notes" => name == "mergestrategy",
                "init" => name == "defaultbranch",
                "index" => name == "version",
                "gpg" => name == "format",
                "commit" or "tag" => name == "gpgsign",
                "gc" => name is "auto" or "autopacklimit" or "autodetach" or "pruneexpire" or "reflogexpire",
                "pack" => name is "window" or "depth" or "threads" or "compression",
                "i18n" or "color" or "column" or "advice" => true,
                _ => false
            };
        }

        return sec switch
        {
            "remote" => HarmlessRemoteKeys.Contains(name),
            "branch" => HarmlessBranchKeys.Contains(name),
            "color" => true,
            _ => false
        };
    }

    private static List<Setting>? ListConfig(string configFile)
    {
        var git = GitClient.Executable;
        if (string.IsNullOrEmpty(git)) return null;

        var rootDir = Path.GetPathRoot(configFile) ?? Path.GetTempPath();
        var env = new Dictionary<string, string?>
        {
            ["GIT_DIR"] = null,
            ["GIT_WORK_TREE"] = null,
            ["GIT_COMMON_DIR"] = null,
            ["GIT_CEILING_DIRECTORIES"] = rootDir,
            ["GIT_TERMINAL_PROMPT"] = "0",
            ["LC_MESSAGES"] = "C"
        };

        var res = Tools.Run(git, ["config", "--file", configFile, "--no-includes", "--null", "--list"],
            environment: env, workingDirectory: rootDir);
        if (res.ExitCode != 0) return null;

        var list = new List<Setting>();
        var raw = res.Text;
        foreach (var entry in raw.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var nl = entry.IndexOf('\n');
            if (nl < 0)
                list.Add(new Setting(entry, null));
            else
                list.Add(new Setting(entry[..nl], entry[(nl + 1)..]));
        }
        return list;
    }

    private static string RenderConfig(List<Setting> settings)
    {
        static string Quote(string t) =>
            "\"" + t.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\t", "\\t") + "\"";

        var sb = new StringBuilder();
        var header = string.Empty;
        foreach (var s in settings)
        {
            var wanted = s.Subsection is not null
                ? $"[{s.Section} \"{s.Subsection.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"]"
                : $"[{s.Section}]";
            if (wanted != header)
            {
                sb.Append(wanted).Append('\n');
                header = wanted;
            }
            sb.Append('\t').Append(s.Name);
            if (s.Value is not null)
                sb.Append(" = ").Append(Quote(s.Value));
            sb.Append('\n');
        }
        return sb.ToString();
    }

    public static void ClearCache()
    {
        lock (LockObj) Checked.Clear();
    }
}

public interface IServerTrustStore
{
    bool IsTrusted(string address);
    void Trust(string address);
}

public sealed class MemoryServerTrust : IServerTrustStore
{
    private readonly object _lock = new();
    private readonly HashSet<string> _addresses = new(StringComparer.Ordinal);

    public bool IsTrusted(string address)
    {
        lock (_lock) return _addresses.Contains(address);
    }

    public void Trust(string address)
    {
        lock (_lock) _addresses.Add(address);
    }
}

public static class ServerTrust
{
    public static IServerTrustStore Store { get; set; } = new MemoryServerTrust();
}
