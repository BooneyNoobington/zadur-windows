using System.Diagnostics;
using System.Text;

namespace Zadur.Core.Platform;

public sealed record ProcessResult(int ExitCode, byte[] StdOut, string StdErr)
{
    public string Text => Encoding.UTF8.GetString(StdOut);
}

public static class Tools
{
    private static readonly string[] ExtraSearchFolders =
    [
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "OpenSSH"),
        @"C:\Program Files\Git\cmd",
        @"C:\Program Files\Git\usr\bin",
        @"C:\Program Files (x86)\GnuPG\bin",
        @"C:\Program Files\GnuPG\bin",
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pandoc"),
        @"C:\Program Files\Pandoc",
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Links"),
    ];

    public static string? FindExecutable(string name, IEnumerable<string>? extraFolders = null)
    {
        var candidates = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? new[] { name }
            : new[] { name + ".exe", name };

        var searchDirs = new List<string>();
        if (extraFolders is not null) searchDirs.AddRange(extraFolders);

        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        searchDirs.AddRange(pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        searchDirs.AddRange(ExtraSearchFolders);

        foreach (var dir in searchDirs)
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            foreach (var cand in candidates)
            {
                try
                {
                    var full = Path.Combine(dir, cand);
                    if (File.Exists(full))
                        return full;
                }
                catch
                {
                    // ignore malformed PATH entries
                }
            }
        }
        return null;
    }

    private static string[] BundledGitFolders
    {
        get
        {
            var baseDir = AppContext.BaseDirectory;
            return
            [
                Path.Combine(baseDir, "git", "cmd"),
                Path.Combine(baseDir, "git", "mingw64", "bin"),
            ];
        }
    }

    private static string[] BundledUsrBinFolders =>
        [Path.Combine(AppContext.BaseDirectory, "git", "usr", "bin")];

    public static string? BundledGitExecutable
    {
        get
        {
            foreach (var dir in BundledGitFolders)
            {
                var p = Path.Combine(dir, "git.exe");
                if (File.Exists(p)) return p;
            }
            return null;
        }
    }

    public static bool IsUsingBundledGit => BundledGitExecutable is not null;

    public static string? GitExecutable => BundledGitExecutable ?? FindExecutable("git");
    public static string? SshExecutable => FindExecutable("ssh") ?? FindExecutable("ssh", BundledUsrBinFolders);
    public static string? SshKeygenExecutable => FindExecutable("ssh-keygen") ?? FindExecutable("ssh-keygen", BundledUsrBinFolders);
    public static string? SshAddExecutable => FindExecutable("ssh-add") ?? FindExecutable("ssh-add", BundledUsrBinFolders);
    public static string? GpgExecutable => FindExecutable("gpg");
    public static string? SmimesignExecutable => FindExecutable("smimesign");

    public static string? AskpassExecutable
    {
        get
        {
            var baseDir = AppContext.BaseDirectory;
            var direct = Path.Combine(baseDir, "Zadur.Askpass.exe");
            if (File.Exists(direct)) return direct;
            return null;
        }
    }

    public static async Task<ProcessResult> RunAsync(
        string executable,
        IEnumerable<string> arguments,
        byte[]? input = null,
        IReadOnlyDictionary<string, string?>? environment = null,
        string? workingDirectory = null,
        CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8
        };

        if (!string.IsNullOrEmpty(workingDirectory))
            psi.WorkingDirectory = workingDirectory;

        foreach (var arg in arguments)
            psi.ArgumentList.Add(arg);

        if (environment is not null)
        {
            foreach (var (k, v) in environment)
            {
                if (v is null) psi.Environment.Remove(k);
                else psi.Environment[k] = v;
            }
        }

        using var process = new Process { StartInfo = psi };
        process.Start();

        var outMs = new MemoryStream();
        var readOut = Task.Run(async () =>
        {
            await process.StandardOutput.BaseStream.CopyToAsync(outMs, ct);
        }, ct);

        var readErr = process.StandardError.ReadToEndAsync(ct);

        if (input is { Length: > 0 })
        {
            await process.StandardInput.BaseStream.WriteAsync(input, ct).ConfigureAwait(false);
            await process.StandardInput.BaseStream.FlushAsync(ct).ConfigureAwait(false);
        }
        process.StandardInput.Close();

        await Task.WhenAll(readOut, readErr, process.WaitForExitAsync(ct)).ConfigureAwait(false);
        return new ProcessResult(process.ExitCode, outMs.ToArray(), readErr.Result);
    }

    public static ProcessResult Run(
        string executable,
        IEnumerable<string> arguments,
        byte[]? input = null,
        IReadOnlyDictionary<string, string?>? environment = null,
        string? workingDirectory = null)
        => Task.Run(() => RunAsync(executable, arguments, input, environment, workingDirectory)).GetAwaiter().GetResult();
}
