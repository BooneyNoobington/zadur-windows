using System.Globalization;
using System.Text;
using Zadur.Core.Crypto;
using Zadur.Core.Platform;

namespace Zadur.Core.Git;

public sealed class GitException(IReadOnlyList<string> arguments, int exitCode, string stdErr)
    : Exception($"git {arguments.FirstOrDefault() ?? ""} fehlgeschlagen ({exitCode}): {stdErr.Trim()}")
{
    public IReadOnlyList<string> Arguments { get; } = arguments;
    public int ExitCode { get; } = exitCode;
    public string StdErr { get; } = stdErr;
}

public sealed class GitClient : IGitEngine
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    public static string Executable { get; set; } = Tools.GitExecutable ?? "git";

    public string DirectoryPath { get; }
    public bool IsRepositoryRoot { get; }

    public GitClient(string directoryPath, bool isRepositoryRoot = false)
    {
        DirectoryPath = Path.GetFullPath(directoryPath);
        IsRepositoryRoot = isRepositoryRoot;
    }

    private static List<string> IsolationArgs()
    {
        var hooksDir = AppPaths.EnsureEmptyHooksFolder();
        return
        [
            "-c", $"core.hooksPath={hooksDir}",
            "-c", "core.quotePath=false",
            "-c", "core.autocrlf=false",
            "-c", "core.precomposeunicode=true",
            "-c", "core.fsmonitor=false",
            "-c", "protocol.ext.allow=never",
            "-c", "log.showSignature=false",
            "-c", "diff.ignoreSubmodules=all",
            "-c", "submodule.recurse=false",
            "-c", "fetch.recurseSubmodules=false",
            "-c", "commit.gpgsign=false",
            "-c", "tag.gpgsign=false",
            "-c", "pull.rebase=false",
            "-c", "init.defaultBranch=main",
            "-c", "advice.detachedHead=false",
            "-c", "color.ui=false"
        ];
    }

    public async Task<ProcessResult> RunAsync(
        IReadOnlyList<string> arguments,
        byte[]? input = null,
        IReadOnlyDictionary<string, string?>? environment = null,
        ISet<int>? allowedStatus = null,
        bool retryUnsigned = true,
        CancellationToken ct = default)
    {
        var signs = arguments.Contains(Signing.Marker, StringComparer.Ordinal);
        var env = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (signs && Signing.Current is not null)
        {
            foreach (var kv in Signing.Current.Environment())
                env[kv.Key] = kv.Value;
        }
        if (environment is not null)
        {
            foreach (var kv in environment)
                env[kv.Key] = kv.Value;
        }

        try
        {
            return await RunOnceAsync(arguments, input, env, allowedStatus, ct);
        }
        catch (GitException ex) when (signs && retryUnsigned)
        {
            var unsignedArgs = Signing.StripSigningArguments(arguments);
            try
            {
                var fallback = await RunOnceAsync(unsignedArgs, input, env, allowedStatus, ct);
                Signing.OnFailure?.Invoke(Signing.Explain(ex.StdErr));
                return fallback;
            }
            catch
            {
                throw ex;
            }
        }
    }

    private async Task<ProcessResult> RunOnceAsync(
        IReadOnlyList<string> arguments,
        byte[]? input,
        IReadOnlyDictionary<string, string?> extraEnv,
        ISet<int>? allowedStatus,
        CancellationToken ct)
    {
        if (IsRepositoryRoot)
            RepositoryGuard.Secure(DirectoryPath);

        var env = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["GIT_TERMINAL_PROMPT"] = "0",
            ["LC_MESSAGES"] = "C",
            ["GIT_PAGER"] = "cat"
        };

        if (IsRepositoryRoot)
        {
            var parent = Path.GetDirectoryName(DirectoryPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (!string.IsNullOrEmpty(parent))
                env["GIT_CEILING_DIRECTORIES"] = parent;
            env["GIT_DIR"] = Path.Combine(DirectoryPath, ".git");
            env["GIT_WORK_TREE"] = DirectoryPath;
        }

        foreach (var kv in extraEnv)
            env[kv.Key] = kv.Value;

        var fullArgs = IsolationArgs();
        fullArgs.AddRange(arguments);

        var result = await Tools.RunAsync(Executable, fullArgs, input, env, DirectoryPath, ct);
        var allowed = allowedStatus ?? new HashSet<int> { 0 };
        if (allowedStatus is not null && allowedStatus.Count == 0)
            return result; // empty set means allow any status
        if (!allowed.Contains(result.ExitCode))
            throw new GitException(arguments, result.ExitCode, result.StdErr);
        return result;
    }

    public Task InitRepositoryAsync() => RunAsync(["init", "--quiet", "--initial-branch=main"]);

    public async Task<string?> HeadCommitAsync()
    {
        var res = await RunAsync(["rev-parse", "--verify", "--quiet", "HEAD"], allowedStatus: new HashSet<int> { 0, 1 });
        return res.ExitCode == 0 ? res.Text.Trim() : null;
    }

    public async Task<string?> CurrentBranchAsync()
    {
        var res = await RunAsync(["symbolic-ref", "--quiet", "--short", "HEAD"], allowedStatus: new HashSet<int> { 0, 1 });
        var name = res.ExitCode == 0 ? res.Text.Trim() : null;
        return string.IsNullOrEmpty(name) ? null : name;
    }

    public async Task<List<string>> ChangedPathsAsync()
    {
        var res = await RunAsync(["status", "--porcelain=v2", "-z", "--untracked-files=all", "--ignore-submodules=all"]);
        var records = res.Text.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var paths = new List<string>();
        for (var i = 0; i < records.Length; i++)
        {
            var rec = records[i];
            if (rec.Length < 2) continue;
            switch (rec[0])
            {
                case '1':
                {
                    var parts = rec.Split(' ', 9);
                    if (parts.Length == 9) paths.Add(parts[8]);
                    break;
                }
                case '2':
                {
                    var parts = rec.Split(' ', 10);
                    if (parts.Length == 10) paths.Add(parts[9]);
                    if (i + 1 < records.Length) paths.Add(records[++i]);
                    break;
                }
                case 'u':
                {
                    var parts = rec.Split(' ', 11);
                    if (parts.Length == 11) paths.Add(parts[10]);
                    break;
                }
                case '?':
                    paths.Add(rec[2..]);
                    break;
            }
        }
        return paths;
    }

    public async Task<List<string>> IdentityArgumentsAsync(string fallbackName, bool sign = true)
    {
        var nameRes = await RunAsync(["config", "user.name"], allowedStatus: new HashSet<int> { 0, 1 });
        var emailRes = await RunAsync(["config", "user.email"], allowedStatus: new HashSet<int> { 0, 1 });
        var args = new List<string>();

        if (nameRes.ExitCode != 0 || string.IsNullOrWhiteSpace(nameRes.Text))
            args.AddRange(["-c", $"user.name={(string.IsNullOrWhiteSpace(fallbackName) ? "Zadur" : fallbackName)}"]);
        if (emailRes.ExitCode != 0 || string.IsNullOrWhiteSpace(emailRes.Text))
            args.AddRange(["-c", "user.email=zadur@localhost"]);

        if (sign && Signing.Current is not null)
            args.AddRange(Signing.Current.GitArguments());

        return args;
    }

    public async Task<string> CommitAllAsync(string message, IReadOnlyList<string>? identity = null)
    {
        await RunAsync(["add", "--all"]);
        var args = new List<string>();
        if (identity is not null) args.AddRange(identity);
        args.AddRange(["commit", "--quiet", "--file=-"]);
        await RunAsync(args, input: Utf8NoBom.GetBytes(message));
        return await HeadCommitAsync() ?? string.Empty;
    }

    public Task AddNoteAsync(string text, string commit) =>
        RunAsync(["notes", "add", "--force", "--file=-", commit], input: Utf8NoBom.GetBytes(text));

    public async Task<byte[]?> ShowAsync(string path, string revision)
    {
        var res = await RunAsync(["show", $"{revision}:{path}"], allowedStatus: new HashSet<int> { 0, 128 });
        return res.ExitCode == 0 ? res.StdOut : null;
    }

    public async Task<Dictionary<string, byte[]>> BlobsAsync(IReadOnlyList<string> ids)
    {
        var result = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        if (ids.Count == 0) return result;

        var input = Utf8NoBom.GetBytes(string.Join("\n", ids) + "\n");
        var res = await RunAsync(["cat-file", "--batch"], input: input);
        var bytes = res.StdOut;
        var idx = 0;

        while (idx < bytes.Length)
        {
            var nl = Array.IndexOf(bytes, (byte)'\n', idx);
            if (nl < 0) break;
            var header = Encoding.UTF8.GetString(bytes, idx, nl - idx).TrimEnd('\r').Split(' ');
            idx = nl + 1;
            if (header.Length == 3 && int.TryParse(header[2], out var size) && idx + size <= bytes.Length)
            {
                var blob = new byte[size];
                Buffer.BlockCopy(bytes, idx, blob, 0, size);
                result[header[0]] = blob;
                idx += size + 1; // skip trailing LF
            }
        }
        return result;
    }

    public async Task<List<string>> RefsMatchingAsync(string pattern)
    {
        var res = await RunAsync(["for-each-ref", "--format=%(refname)", pattern], allowedStatus: new HashSet<int> { 0, 128 });
        if (res.ExitCode != 0) return [];
        return res.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    }

    public async Task<string?> ResolveAsync(string revision)
    {
        var res = await RunAsync(["rev-parse", "--verify", "--quiet", revision], allowedStatus: new HashSet<int> { 0, 1, 128 });
        if (res.ExitCode != 0) return null;
        var s = res.Text.Trim();
        return string.IsNullOrEmpty(s) ? null : s;
    }

    public async Task<List<GitCommit>> LogAsync(
        IReadOnlyList<string> revisions,
        string? hiding = null,
        string? path = null,
        bool followRenames = true,
        int? limit = null)
    {
        var known = new List<string>();
        foreach (var rev in revisions)
        {
            if (rev.StartsWith("--", StringComparison.Ordinal) || await ResolveAsync(rev) is not null)
                known.Add(rev);
        }
        if (known.Count == 0) return [];

        if (!string.IsNullOrEmpty(hiding) && await ResolveAsync(hiding) is not null)
            known.Add("^" + hiding);

        return await LogRawAsync(known, path, followRenames && revisions.Count == 1, limit);
    }

    public async Task<List<GitCommit>> LogRawAsync(
        IReadOnlyList<string> revisions,
        string? path = null,
        bool follow = true,
        int? limit = null)
    {
        if (revisions.Count == 0) return [];

        var args = new List<string>
        {
            "log",
            "--format=%x1e%H%x1f%P%x1f%aI%x1f%an%x1f%ae%x1f%s%x1f%b%x1f%N%x1f"
        };
        if (limit is not null) args.Add($"--max-count={limit.Value}");
        if (path is not null)
        {
            args.Add("--name-only");
            if (follow) args.Add("--follow");
        }
        args.AddRange(revisions);
        args.Add("--");
        if (path is not null) args.Add(path);

        var res = await RunAsync(args, allowedStatus: new HashSet<int> { 0, 128 });
        if (res.ExitCode != 0) return [];

        var commits = new List<GitCommit>();
        foreach (var record in res.Text.Split('\x1e', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = record.Split('\x1f');
            if (fields.Length < 9) continue;

            var parents = fields[1].Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
            var date = DateTimeOffset.TryParse(fields[2], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt)
                ? dt : DateTimeOffset.MinValue;
            var note = fields[7].Trim();
            var pathLine = fields[8].Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();

            commits.Add(new GitCommit(
                fields[0].Trim(),
                parents,
                date,
                fields[3],
                fields[4],
                fields[5],
                fields[6].Trim(),
                string.IsNullOrEmpty(note) ? null : note,
                pathLine));
        }

        return commits;
    }

    public async Task<string?> IntegrityProblemAsync()
    {
        if (await HeadCommitAsync() is null) return null;
        try
        {
            var res = await RunAsync(
                ["-c", "core.commitGraph=false", "-c", "core.multiPackIndex=false",
                 "fsck", "--connectivity-only", "--no-progress", "--no-dangling"],
                allowedStatus: new HashSet<int> { 0, 1, 2 });
            if (res.ExitCode == 0) return null;
            var msg = (res.StdErr + "\n" + res.Text).Trim();
            return string.IsNullOrEmpty(msg) ? "git fsck meldet Fehler" : msg;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    public async Task<List<string>> ReferencesUnderAsync(string prefix)
    {
        var pattern = prefix.EndsWith('/') ? prefix[..^1] : prefix;
        var all = await RefsMatchingAsync(pattern);
        return all.Where(r => r.StartsWith(prefix, StringComparison.Ordinal)).OrderBy(r => r, StringComparer.Ordinal).ToList();
    }

    public async Task<Dictionary<string, string>> FilesAtAsync(string revision)
    {
        var res = await RunAsync(["ls-tree", "-r", "-z", "--full-tree", revision]);
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var rec in res.Text.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var tab = rec.IndexOf('\t');
            if (tab < 0) continue;
            var meta = rec[..tab].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (meta.Length == 3 && meta[1] == "blob")
                files[rec[(tab + 1)..]] = meta[2];
        }
        return files;
    }

    public async Task<bool> IsAncestorAsync(string ancestor, string commit)
    {
        var res = await RunAsync(["merge-base", "--is-ancestor", ancestor, commit], allowedStatus: new HashSet<int> { 0, 1, 128 });
        return res.ExitCode == 0;
    }

    public async Task<string> WorkingTreeAsync()
    {
        var tempIndex = Path.Combine(Path.GetTempPath(), $"zadur-index-{Guid.NewGuid():N}");
        var env = new Dictionary<string, string?> { ["GIT_INDEX_FILE"] = tempIndex };
        try
        {
            if (await HeadCommitAsync() is not null)
                await RunAsync(["read-tree", "HEAD"], environment: env);
            await RunAsync(["add", "--all"], environment: env);
            var res = await RunAsync(["write-tree"], environment: env);
            return res.Text.Trim();
        }
        finally
        {
            try { if (File.Exists(tempIndex)) File.Delete(tempIndex); } catch { /* ignore */ }
        }
    }

    public async Task<string> CommitTreeAsync(string tree, IReadOnlyList<string> parents, string message, string fallbackName)
    {
        var identity = await IdentityArgumentsAsync(fallbackName, sign: false);
        var args = new List<string>(identity) { "commit-tree", tree };
        foreach (var p in parents) args.AddRange(["-p", p]);
        args.AddRange(["-F", "-"]);
        var res = await RunAsync(args, input: Utf8NoBom.GetBytes(message));
        return res.Text.Trim();
    }

    public Task SetReferenceAsync(string name, string commit) =>
        RunAsync(["update-ref", name, commit]);

    public async Task<(int Ahead, int Behind)?> AheadBehindAsync(string revision, string other)
    {
        var res = await RunAsync(["rev-list", "--left-right", "--count", $"{revision}...{other}"], allowedStatus: new HashSet<int> { 0, 128 });
        if (res.ExitCode != 0) return null;
        var parts = res.Text.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 2 && int.TryParse(parts[0], out var ahead) && int.TryParse(parts[1], out var behind))
            return (ahead, behind);
        return null;
    }

    public async Task<string?> MergeBaseAsync(string revision, string other)
    {
        var res = await RunAsync(["merge-base", revision, other], allowedStatus: new HashSet<int> { 0, 1, 128 });
        if (res.ExitCode != 0) return null;
        var s = res.Text.Trim();
        return string.IsNullOrEmpty(s) ? null : s;
    }

    public async Task<string?> BranchDescriptionAsync(string branch)
    {
        var res = await RunAsync(["config", "--get", $"branch.{branch}.description"], allowedStatus: new HashSet<int> { 0, 1 });
        if (res.ExitCode != 0) return null;
        var s = res.Text.Trim();
        return string.IsNullOrEmpty(s) ? null : s;
    }

    public Task SetBranchDescriptionAsync(string branch, string text) =>
        RunAsync(["config", $"branch.{branch}.description", text]);

    public Task CreateBranchAsync(string name, string revision) =>
        RunAsync(["branch", "--quiet", name, revision]);

    public Task RenameBranchAsync(string name, string newName) =>
        RunAsync(["branch", "--move", name, newName]);

    public Task SwitchBranchAsync(string branch) =>
        RunAsync(["switch", "--quiet", branch]);

    public Task FastForwardAsync(string commit) =>
        RunAsync(["merge", "--ff-only", "--quiet", commit]);

    public async Task<List<GitTag>> TagsUnderAsync(string prefix)
    {
        var res = await RunAsync([
            "for-each-ref", "--sort=-creatordate",
            "--format=%(refname)%1f%(*objectname)%1f%(objectname)%1f%(creatordate:iso-strict)%1f%(contents:subject)%1f%(contents:body)%1e",
            "refs/tags/" + prefix
        ], allowedStatus: new HashSet<int> { 0, 128 });
        if (res.ExitCode != 0) return [];

        var tags = new List<GitTag>();
        var fullPrefix = "refs/tags/" + prefix;
        foreach (var rec in res.Text.Split('\x1e', StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = rec.Trim('\r', '\n');
            var fields = trimmed.Split('\x1f');
            if (fields.Length < 6 || !fields[0].StartsWith(fullPrefix, StringComparison.Ordinal)) continue;
            var commit = string.IsNullOrEmpty(fields[1]) ? fields[2] : fields[1];
            var date = DateTimeOffset.TryParse(fields[3], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt)
                ? dt : DateTimeOffset.MinValue;
            var body = fields[5].Trim();
            var message = string.IsNullOrEmpty(body) ? fields[4] : fields[4] + "\n\n" + body;
            tags.Add(new GitTag(fields[0]["refs/tags/".Length..], commit, date, message));
        }
        return tags;
    }

    public async Task CreateTagAsync(string name, string revision, string message, string fallbackName)
    {
        var identity = await IdentityArgumentsAsync(fallbackName, sign: true);
        var args = new List<string>(identity) { "tag", "--annotate", "--file=-", name, revision };
        await RunAsync(args, input: Utf8NoBom.GetBytes(message));
    }

    public async Task<Dictionary<string, string>> NotesInAsync(string notesRef)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (await ResolveAsync(notesRef) is null) return result;
        var res = await RunAsync(["notes", $"--ref={notesRef}", "list"], allowedStatus: new HashSet<int> { 0, 1 });
        if (res.ExitCode != 0) return result;

        var pairs = new List<(string NoteOid, string Commit)>();
        foreach (var line in res.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split(' ');
            if (parts.Length == 2) pairs.Add((parts[0], parts[1]));
        }
        if (pairs.Count == 0) return result;

        var blobs = await BlobsAsync(pairs.Select(p => p.NoteOid).Distinct().ToList());
        foreach (var (noteOid, commit) in pairs)
        {
            if (blobs.TryGetValue(noteOid, out var data))
                result.TryAdd(commit, Encoding.UTF8.GetString(data));
        }
        return result;
    }

    public async Task SetNoteAsync(string text, string commit, string notesRef, string fallbackName)
    {
        var identity = await IdentityArgumentsAsync(fallbackName, sign: false);
        var args = new List<string>(identity) { "notes", $"--ref={notesRef}", "add", "--force", "--file=-", commit };
        await RunAsync(args, input: Utf8NoBom.GetBytes(text));
    }

    public async Task MergeNotesAsync(string otherRef, string intoRef, string fallbackName)
    {
        var identity = await IdentityArgumentsAsync(fallbackName, sign: false);
        var args = new List<string>(identity) { "notes", $"--ref={intoRef}", "merge", "--quiet", "--strategy=cat_sort_uniq", otherRef };
        await RunAsync(args, allowedStatus: new HashSet<int> { 0, 1 });
    }

    public async Task<Dictionary<string, SignatureInfo>> SignaturesOfAsync(
        IReadOnlyList<string> revisions, IReadOnlyList<SshPublicKey> knownKeys)
    {
        var result = new Dictionary<string, SignatureInfo>(StringComparer.Ordinal);
        if (revisions.Count == 0) return result;

        var allowedSignersPath = Path.Combine(Path.GetTempPath(), $"zadur-signers-{Guid.NewGuid():N}");
        try
        {
            var lines = string.Join("", knownKeys.Select(k => $"* {k.Key}\n"));
            await File.WriteAllTextAsync(allowedSignersPath, lines, Utf8NoBom);

            var verifyArgs = new List<string>
            {
                "-c", $"gpg.ssh.program={Tools.SshKeygenExecutable ?? "ssh-keygen"}",
                "-c", $"gpg.ssh.allowedSignersFile={allowedSignersPath}"
            };
            if (Tools.SmimesignExecutable is { } smime)
                verifyArgs.AddRange(["-c", $"gpg.x509.program={smime}"]);
            if (Tools.GpgExecutable is { } gpg)
                verifyArgs.AddRange(["-c", $"gpg.program={gpg}"]);

            for (var i = 0; i < revisions.Count; i += 200)
            {
                var chunk = revisions.Skip(i).Take(200).ToList();
                var args = new List<string>(verifyArgs) { "log", "--no-walk=unsorted", "--format=%x1e%G?%x1f%GK%x1f%GS" };
                args.AddRange(chunk);

                var res = await RunAsync(args, allowedStatus: new HashSet<int> { 0, 128 });
                if (res.ExitCode != 0) continue;

                var records = res.Text.Split('\x1e', StringSplitOptions.RemoveEmptyEntries);
                for (var j = 0; j < Math.Min(chunk.Count, records.Length); j++)
                {
                    var fields = records[j].Trim('\r', '\n').Split('\x1f');
                    if (fields.Length == 0) continue;
                    var state = SignatureInfo.FromGitCode(fields[0]);
                    var key = fields.Length > 1 ? fields[1] : string.Empty;
                    var signer = fields.Length > 2 ? fields[2] : string.Empty;
                    result[chunk[j]] = new SignatureInfo(state, key, signer);
                }
            }
        }
        finally
        {
            try { if (File.Exists(allowedSignersPath)) File.Delete(allowedSignersPath); } catch { /* ignore */ }
        }

        return result;
    }
}
