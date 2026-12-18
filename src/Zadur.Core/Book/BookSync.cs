using System.Text.RegularExpressions;
using Zadur.Core.Git;
using Zadur.Core.Model;
using Zadur.Core.Platform;

namespace Zadur.Core.Books;

public sealed class SyncResult
{
    public int PulledVersions { get; set; }
    public List<string> UpdatedExperiments { get; } = [];
    public bool Pushed { get; set; }
    public bool NeedsMerge { get; set; }
    public bool ServerHasNew { get; set; }
    public List<string> Warnings { get; } = [];
    public bool ChangedFiles => PulledVersions > 0 || UpdatedExperiments.Count > 0;
}

public abstract record RemoteCheck
{
    public sealed record Empty : RemoteCheck;
    public sealed record SameBook(int Ahead, int Behind, bool IsZadurBook) : RemoteCheck;
    public sealed record Unrelated : RemoteCheck;
}

public enum SyncErrorKind
{
    NotConnected,
    Unreachable,
    UnrelatedServer,
    NotAZadurBook,
    NoRepository,
    CannotCreateRepository,
    UntrustedServer
}

public sealed class SyncException(SyncErrorKind kind, string message) : Exception(message)
{
    public SyncErrorKind Kind { get; } = kind;

    public static SyncException FromGitStderr(string stderr)
    {
        var lower = stderr.ToLowerInvariant();
        if (lower.Contains("does not appear to be a git repository") ||
            lower.Contains("repository not found") ||
            (lower.Contains("not found") && lower.Contains("repository")))
        {
            return new SyncException(SyncErrorKind.NoRepository, "Unter dieser Adresse gibt es noch kein Repository.");
        }
        return new SyncException(SyncErrorKind.Unreachable, $"Der Server ist nicht erreichbar: {Explain(stderr)}");
    }

    public static string Explain(string stderr)
    {
        var lower = stderr.ToLowerInvariant();
        if (lower.Contains("could not resolve hostname") || lower.Contains("name or service not known"))
            return "Der Servername ist unbekannt – Adresse prüfen oder Netzwerk/VPN verbinden.";
        if (lower.Contains("connection timed out") || lower.Contains("operation timed out") || lower.Contains("network is unreachable"))
            return "Keine Verbindung zum Server (Zeitüberschreitung).";
        if (lower.Contains("connection refused"))
            return "Der Server lehnt die Verbindung ab.";
        if (lower.Contains("host key verification failed"))
            return "Der Server ist diesem PC noch unbekannt. Einmal im Terminal verbinden (z. B. mit „ssh“) und den Schlüssel bestätigen.";
        if (lower.Contains("permission denied") || lower.Contains("authentication failed") ||
            lower.Contains("could not read username") || lower.Contains("could not read password") ||
            lower.Contains("invalid username or password"))
        {
            return "Anmeldung abgelehnt – SSH-Schlüssel bzw. Benutzername und Passwort für diesen Server prüfen.";
        }
        if (lower.Contains("not found") || lower.Contains("does not appear to be a git repository") || lower.Contains("does not exist"))
            return "Unter dieser Adresse gibt es kein Repository. Bei Gitea muss es vorher angelegt sein (gern leer).";

        var first = stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        return first ?? "Unbekannter Fehler";
    }
}

public static partial class ServerAddress
{
    [GeneratedRegex(@"^([^\s/:]+@)?([^\s/:]+):(\d{1,5})/(.+)$")]
    private static partial Regex ShortPortRegex();

    public static string? SuggestionForPortInShortForm(string address)
    {
        var trimmed = address.Trim();
        if (trimmed.Contains("://", StringComparison.Ordinal)) return null;
        var m = ShortPortRegex().Match(trimmed);
        if (!m.Success) return null;
        return $"ssh://{m.Groups[1].Value}{m.Groups[2].Value}:{m.Groups[3].Value}/{m.Groups[4].Value}";
    }
}

public sealed partial class Book
{
    private const string KeySshOptions = "-o BatchMode=yes -o ConnectTimeout=15";
    private const string PasswordSshOptions =
        "-o BatchMode=no -o NumberOfPasswordPrompts=1 -o PubkeyAuthentication=no " +
        "-o PreferredAuthentications=keyboard-interactive,password -o StrictHostKeyChecking=accept-new -o ConnectTimeout=15";

    private static (Dictionary<string, string?> Env, AskpassServer? Askpass) BuildNetworkEnvironment(
        string? address, ServerLogin? explicitLogin = null, string? ownSshCommand = null)
    {
        var endpoint = address is not null ? ServerEndpoint.Parse(address) : null;
        var sshExe = (Tools.SshExecutable ?? "ssh").Replace('\\', '/');
        if (endpoint is not null)
        {
            var login = explicitLogin ?? ServerLogins.Store.GetLogin(endpoint);
            if (login is not null)
            {
                var askpass = new AskpassServer(login);
                var env = new Dictionary<string, string?>(askpass.EnvironmentVariables)
                {
                    ["GIT_CONFIG_COUNT"] = "1",
                    ["GIT_CONFIG_KEY_0"] = "credential.helper",
                    ["GIT_CONFIG_VALUE_0"] = ""
                };
                if (endpoint.Protocol == ServerProtocol.Ssh)
                    env["GIT_SSH_COMMAND"] = $"\"{sshExe}\" {PasswordSshOptions}";
                return (env, askpass);
            }
        }

        if (endpoint is not null && endpoint.Protocol != ServerProtocol.Ssh)
            return (new Dictionary<string, string?>(), null);

        if (address is not null && endpoint is null)
            return (new Dictionary<string, string?>(), null);

        var existing = Environment.GetEnvironmentVariable("GIT_SSH_COMMAND");
        if (!string.IsNullOrEmpty(existing))
            return (new Dictionary<string, string?> { ["GIT_SSH_COMMAND"] = $"{existing} {KeySshOptions}" }, null);

        var baseCmd = !string.IsNullOrEmpty(ownSshCommand) ? ownSshCommand : $"\"{sshExe}\"";
        return (new Dictionary<string, string?> { ["GIT_SSH_COMMAND"] = $"{baseCmd} {KeySshOptions}" }, null);
    }

    private async Task<ProcessResult> NetworkAsync(
        IReadOnlyList<string> arguments,
        string? explicitUrl = null,
        ServerLogin? login = null,
        ISet<int>? allowedStatus = null)
    {
        string? address;
        if (explicitUrl is not null)
        {
            address = explicitUrl;
        }
        else
        {
            var urls = await RemoteUrlsAsync();
            var untrusted = urls.FirstOrDefault(u => !ServerTrust.Store.IsTrusted(u));
            if (untrusted is not null)
                throw new SyncException(SyncErrorKind.UntrustedServer, $"Das Buch nennt einen unbekannten Server: {untrusted}");
            address = urls.FirstOrDefault();
        }

        var ownSsh = (await ZadurKeyAsync())?.SshCommand;
        var (env, askpass) = BuildNetworkEnvironment(address, login, ownSsh);
        using (askpass)
        {
            var res = await Git.RunAsync(arguments, environment: env, allowedStatus: new HashSet<int>());
            var ok = allowedStatus ?? new HashSet<int> { 0 };
            if (!ok.Contains(res.ExitCode))
                throw SyncException.FromGitStderr(res.StdErr);
            return res;
        }
    }

    public async Task<string?> RemoteUrlAsync() => (await RemoteUrlsAsync()).FirstOrDefault();

    public async Task<List<string>> RemoteUrlsAsync()
    {
        var res = await Git.RunAsync(["config", "--get-all", $"remote.{RemoteName}.url"], allowedStatus: new HashSet<int> { 0, 1 });
        if (res.ExitCode != 0) return [];
        return res.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    }

    public async Task<string?> UntrustedServerAsync() =>
        (await RemoteUrlsAsync()).FirstOrDefault(u => !ServerTrust.Store.IsTrusted(u));

    public async Task TrustServerAsync()
    {
        foreach (var url in await RemoteUrlsAsync())
            ServerTrust.Store.Trust(url);
    }

    public async Task<RemoteCheck> CheckRemoteAsync(string url, ServerLogin? login = null)
    {
        const string probe = "refs/zadur/probe/main";
        var listing = await NetworkAsync(["ls-remote", "--heads", url], explicitUrl: url, login: login);
        var heads = listing.Text
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => l.Split('\t').LastOrDefault())
            .Where(h => !string.IsNullOrEmpty(h))
            .Cast<string>()
            .ToList();

        if (heads.Count == 0)
            return new RemoteCheck.Empty();

        var remoteMain = heads.Contains("refs/heads/main") ? "refs/heads/main"
            : heads.Contains("refs/heads/master") ? "refs/heads/master"
            : heads[0];

        await NetworkAsync(["fetch", "--quiet", "--no-tags", url, $"+{remoteMain}:{probe}"], explicitUrl: url, login: login);
        try
        {
            var related = (await Git.RunAsync(["merge-base", "HEAD", probe], allowedStatus: new HashSet<int> { 0, 1 })).ExitCode == 0;
            if (!related)
                return new RemoteCheck.Unrelated();

            var ab = await Git.AheadBehindAsync("HEAD", probe) ?? (0, 0);
            var isZadur = (await Git.RunAsync(["cat-file", "-e", $"{probe}:{Manifest.FileName}"], allowedStatus: new HashSet<int> { 0, 1, 128 })).ExitCode == 0;
            return new RemoteCheck.SameBook(ab.Ahead, ab.Behind, isZadur);
        }
        finally
        {
            await Git.RunAsync(["update-ref", "-d", probe], allowedStatus: new HashSet<int> { 0, 1 });
        }
    }

    public async Task<SyncResult> ConnectAsync(string address, string device, ServerLogin? login = null)
    {
        var url = address.Trim();
        var check = await CheckRemoteAsync(url, login);
        if (check is RemoteCheck.Unrelated)
            throw new SyncException(SyncErrorKind.UnrelatedServer, "Auf dem Server liegt ein anderes Projekt, nicht dieses Buch.");

        if (login is not null && ServerEndpoint.Parse(url) is { } ep)
        {
            url = ep.AddressWithUser(login.User);
            ServerLogins.Store.Save(login, ServerEndpoint.Parse(url) ?? ep);
        }

        if (await RemoteUrlAsync() is not null)
            await Git.RunAsync(["remote", "set-url", RemoteName, url]);
        else
            await Git.RunAsync(["remote", "add", RemoteName, url]);

        ServerTrust.Store.Trust(url);
        return await SyncAsync(device);
    }

    public async Task DisconnectAsync()
    {
        if (await RemoteUrlAsync() is null) return;
        await Git.RunAsync(["remote", "remove", RemoteName]);
    }

    public async Task<SyncResult> SyncAsync(string device, bool integrate = true)
    {
        if (await RemoteUrlAsync() is null)
            throw new SyncException(SyncErrorKind.NotConnected, "Für dieses Buch ist kein Server eingerichtet.");
        if (await AdoptionInProgressAsync() is not null)
            throw new ExperimentException("Es läuft gerade eine Übernahme.");

        var result = new SyncResult();

        // 1. Fetch branches (--prune) and separately fetch tags + notes (never prune local tags!)
        var branches = await NetworkAsync(["fetch", "--quiet", "--prune", RemoteName, $"+refs/heads/*:refs/remotes/{RemoteName}/*"],
            allowedStatus: new HashSet<int> { 0, 1 });
        if (branches.ExitCode != 0)
            result.Warnings.Add(SyncException.Explain(branches.StdErr));

        var extras = await NetworkAsync(["fetch", "--quiet", RemoteName, "refs/tags/*:refs/tags/*", $"+refs/notes/*:refs/notes/{RemoteName}/*"],
            allowedStatus: new HashSet<int> { 0, 1 });
        if (extras.ExitCode != 0)
            result.Warnings.Add(SyncException.Explain(extras.StdErr));

        await Versions.MergeNotesAsync(RemoteName, Manifest.Authors.FirstOrDefault() ?? "Zadur");

        var main = await MainBranchAsync();
        var current = await CurrentBranchAsync();

        if (!integrate)
        {
            foreach (var localRef in await Git.RefsMatchingAsync("refs/heads"))
            {
                var tracking = $"refs/remotes/{RemoteName}/" + localRef["refs/heads/".Length..];
                if (await Git.ResolveAsync(tracking) is null) continue;
                var rel = await Versions.RelationAsync(localRef, tracking);
                if (rel.Kind == BranchRelationKind.Behind) result.ServerHasNew = true;
                else if (rel.Kind == BranchRelationKind.Diverged)
                {
                    result.ServerHasNew = true;
                    if (localRef == "refs/heads/" + main) result.NeedsMerge = true;
                }
            }
            await PushAsync(device, result);
            return result;
        }

        // 2. Main version integration
        var remoteMainRef = $"refs/remotes/{RemoteName}/{main}";
        if (await Git.ResolveAsync(remoteMainRef) is not null)
        {
            var rel = await Versions.RelationAsync("refs/heads/" + main, remoteMainRef);
            if (rel.Kind == BranchRelationKind.Behind)
            {
                if (current == main)
                {
                    await SaveVersionAsync();
                    var afterSave = await Versions.RelationAsync("refs/heads/" + main, remoteMainRef);
                    if (afterSave.Kind == BranchRelationKind.Behind)
                    {
                        await Git.RunAsync(["merge", "--ff-only", "--quiet", remoteMainRef]);
                        Reload();
                        result.PulledVersions = afterSave.Count;
                    }
                    else
                    {
                        result.NeedsMerge = true;
                    }
                }
                else
                {
                    await Git.RunAsync(["update-ref", "refs/heads/" + main, remoteMainRef]);
                    result.PulledVersions = rel.Count;
                }
            }
            else if (rel.Kind == BranchRelationKind.Diverged)
            {
                result.NeedsMerge = true;
            }
        }

        // 3. Experiments
        var expSync = await Versions.IntegrateExperimentsAsync(RemoteName, current, async () => { await SaveVersionAsync(); });
        if (expSync.MovedCurrent) Reload();
        result.UpdatedExperiments.AddRange(expSync.Updated);
        result.Warnings.AddRange(expSync.Warnings);

        // 4. Push
        await PushAsync(device, result);
        return result;
    }

    private async Task PushAsync(string device, SyncResult result)
    {
        var specs = await Versions.PushSpecsAsync(RemoteName, device, BookVersions.SyncedNotes);
        specs.Add("refs/tags/*:refs/tags/*");

        var args = new List<string> { "push", "--porcelain", RemoteName };
        args.AddRange(specs);

        var output = await NetworkAsync(args, allowedStatus: new HashSet<int> { 0, 1 });
        foreach (var line in output.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!line.StartsWith('!')) continue;
            var fields = line.Split('\t');
            var refPart = fields.Length > 1 ? fields[1].Split(':').LastOrDefault() ?? line : line;
            if (refPart.StartsWith("refs/crea/", StringComparison.Ordinal) || refPart.StartsWith("refs/zadur/", StringComparison.Ordinal))
                continue; // snapshot custom refs ignored if server refuses
            result.Warnings.Add($"Nicht gesendet: {refPart.Replace("refs/heads/", "", StringComparison.Ordinal)} ({fields.LastOrDefault()})");
        }

        result.Pushed = output.ExitCode == 0 || result.Warnings.Count == 0;
        try
        {
            await NetworkAsync(["fetch", "--quiet", RemoteName, $"+refs/heads/*:refs/remotes/{RemoteName}/*"],
                allowedStatus: new HashSet<int> { 0, 1 });
        }
        catch { /* best-effort tracking ref refresh */ }
    }

    public static async Task<Book> CloneAsync(string address, string destinationDir, SshKey? key = null, ServerLogin? login = null)
    {
        var fullDest = Path.GetFullPath(destinationDir);
        if (Directory.Exists(fullDest) || File.Exists(fullDest))
            throw new BookException($"„{Path.GetFileName(fullDest)}“ existiert bereits.");

        var parentDir = Path.GetDirectoryName(fullDest)!;
        Directory.CreateDirectory(parentDir);

        var url = address.Trim();
        if (login is not null && ServerEndpoint.Parse(url) is { } ep)
            url = ep.AddressWithUser(login.User);

        var (env, askpass) = BuildNetworkEnvironment(url, login, key?.SshCommand);
        using (askpass)
        {
            var parentGit = new GitClient(parentDir, isRepositoryRoot: false);
            var res = await parentGit.RunAsync(["clone", "--quiet", "--", url, fullDest], environment: env, allowedStatus: new HashSet<int>());
            if (res.ExitCode != 0)
                throw SyncException.FromGitStderr(res.StdErr);

            if (login is not null && ServerEndpoint.Parse(url) is { } ep2)
            {
                try { ServerLogins.Store.Save(login, ep2); } catch { /* ignore */ }
            }

            if (!File.Exists(Path.Combine(fullDest, Manifest.FileName)))
            {
                try { Directory.Delete(fullDest, recursive: true); } catch { /* ignore */ }
                throw new SyncException(SyncErrorKind.NotAZadurBook, "Auf dem Server liegt kein Zadur-Buch.");
            }

            ServerTrust.Store.Trust(url);
            var book = new Book(fullDest);
            if (key is not null)
                await book.UseKeyAsync(key);

            await book.Versions.IntegrateExperimentsAsync(RemoteName, await book.CurrentBranchAsync(), () => Task.CompletedTask);
            await book.Git.RunAsync(["fetch", "--quiet", RemoteName, $"+refs/notes/*:refs/notes/{RemoteName}/*"],
                environment: env, allowedStatus: new HashSet<int>());
            await book.Versions.MergeNotesAsync(RemoteName, book.Manifest.Authors.FirstOrDefault() ?? "Zadur");
            return book;
        }
    }

    public static async Task CreateRepositoryAsync(string address, ServerLogin? login = null, string? sshCommand = null)
    {
        var ep = ServerEndpoint.Parse(address);
        if (ep is null || ep.Protocol != ServerProtocol.Ssh)
            throw new SyncException(SyncErrorKind.CannotCreateRepository,
                "Zadur kann ein Repository nur über SSH anlegen. Bei Gitea oder GitHub legst du es auf deren Website an.");

        var sshExe = Tools.SshExecutable ?? throw new SyncException(SyncErrorKind.CannotCreateRepository, "ssh.exe wurde nicht gefunden.");
        var (env, askpass) = BuildNetworkEnvironment(address, login, sshCommand);
        using (askpass)
        {
            var args = new List<string>();
            if (login is not null)
            {
                args.AddRange(["-o", "BatchMode=no", "-o", "NumberOfPasswordPrompts=1", "-o", "PubkeyAuthentication=no",
                    "-o", "PreferredAuthentications=keyboard-interactive,password", "-o", "StrictHostKeyChecking=accept-new", "-o", "ConnectTimeout=15"]);
            }
            else
            {
                args.AddRange(["-o", "BatchMode=yes", "-o", "ConnectTimeout=15"]);
            }

            if (ep.Port is not null) args.AddRange(["-p", ep.Port.Value.ToString()]);
            args.Add(ep.User is not null ? $"{ep.User}@{ep.Host}" : ep.Host);
            args.Add($"git init --bare --quiet --initial-branch=main {FormatRemotePath(ep.Path)}");

            var res = await Tools.RunAsync(sshExe, args, environment: env);
            if (res.ExitCode != 0)
            {
                var lower = res.StdErr.ToLowerInvariant();
                if (lower.Contains("git: command not found") || lower.Contains("git: not found"))
                    throw new SyncException(SyncErrorKind.CannotCreateRepository, "Auf dem Server ist git nicht installiert.");
                throw new SyncException(SyncErrorKind.CannotCreateRepository, $"Das Repository ließ sich nicht anlegen: {SyncException.Explain(res.StdErr)}");
            }
        }
    }

    private static string FormatRemotePath(string path)
    {
        static string Quote(string s) => "'" + s.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
        if (path.StartsWith("/~/", StringComparison.Ordinal)) return "~/" + Quote(path[3..]);
        if (path.StartsWith("~/", StringComparison.Ordinal)) return "~/" + Quote(path[2..]);
        return Quote(path);
    }
}
