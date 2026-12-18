using System.Globalization;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Serialization;
using Zadur.Core.Crypto;
using Zadur.Core.Git;
using Zadur.Core.Model;

namespace Zadur.Core.Platform;

public enum SigningOptionKind
{
    ZadurKey,
    SshAgent,
    Smime,
    OpenPgp
}

public sealed class SigningMethod : IEquatable<SigningMethod>
{
    public SigningOptionKind Kind { get; set; }
    public string? KeyPath { get; set; }
    public string? AgentPipeOrSocket { get; set; }
    public string? PublicKey { get; set; }
    public string? Program { get; set; }
    public string? CertificateOrKeyId { get; set; }

    public static SigningMethod ZadurKey(string path) => new() { Kind = SigningOptionKind.ZadurKey, KeyPath = path };
    public static SigningMethod SshAgent(string pipeOrSocket, string publicKey) => new() { Kind = SigningOptionKind.SshAgent, AgentPipeOrSocket = pipeOrSocket, PublicKey = publicKey };
    public static SigningMethod Smime(string program, string certId) => new() { Kind = SigningOptionKind.Smime, Program = program, CertificateOrKeyId = certId };
    public static SigningMethod OpenPgp(string program, string keyId) => new() { Kind = SigningOptionKind.OpenPgp, Program = program, CertificateOrKeyId = keyId };

    public bool Equals(SigningMethod? other) =>
        other is not null &&
        Kind == other.Kind &&
        KeyPath == other.KeyPath &&
        AgentPipeOrSocket == other.AgentPipeOrSocket &&
        PublicKey == other.PublicKey &&
        Program == other.Program &&
        CertificateOrKeyId == other.CertificateOrKeyId;

    public override bool Equals(object? obj) => Equals(obj as SigningMethod);
    public override int GetHashCode() => HashCode.Combine(Kind, KeyPath, AgentPipeOrSocket, PublicKey, Program, CertificateOrKeyId);
}

public sealed class SigningSetup : IEquatable<SigningSetup>
{
    public SigningMethod Method { get; set; } = new();
    public string Label { get; set; } = string.Empty;
    public string Fingerprint { get; set; } = string.Empty;
    public string? Name { get; set; }
    public string? Email { get; set; }

    [JsonIgnore]
    public string Format => Method.Kind switch
    {
        SigningOptionKind.ZadurKey or SigningOptionKind.SshAgent => "ssh",
        SigningOptionKind.Smime => "x509",
        SigningOptionKind.OpenPgp => "openpgp",
        _ => "ssh"
    };

    [JsonIgnore]
    public string? SshPublicKey => Method.Kind switch
    {
        SigningOptionKind.ZadurKey when !string.IsNullOrEmpty(Method.KeyPath) && File.Exists(Method.KeyPath + ".pub")
            => File.ReadAllText(Method.KeyPath + ".pub", Encoding.UTF8).Trim(),
        SigningOptionKind.SshAgent => Method.PublicKey,
        _ => null
    };

    public List<string> GitArguments()
    {
        var args = new List<string>
        {
            "-c", $"gpg.format={Format}",
            "-c", Signing.Marker,
            "-c", "tag.gpgsign=true"
        };

        var keygen = Tools.SshKeygenExecutable ?? "ssh-keygen";
        switch (Method.Kind)
        {
            case SigningOptionKind.ZadurKey:
                args.AddRange(["-c", $"gpg.ssh.program={keygen}", "-c", $"user.signingkey={Method.KeyPath}"]);
                break;
            case SigningOptionKind.SshAgent:
                args.AddRange(["-c", $"gpg.ssh.program={keygen}", "-c", $"user.signingkey=key::{Method.PublicKey}"]);
                break;
            case SigningOptionKind.Smime:
                args.AddRange(["-c", $"gpg.x509.program={Method.Program}", "-c", $"user.signingkey={Method.CertificateOrKeyId}"]);
                break;
            case SigningOptionKind.OpenPgp:
                args.AddRange(["-c", $"gpg.program={Method.Program}", "-c", $"user.signingkey={Method.CertificateOrKeyId}"]);
                break;
        }

        if (!string.IsNullOrWhiteSpace(Name)) args.AddRange(["-c", $"user.name={Name}"]);
        if (!string.IsNullOrWhiteSpace(Email)) args.AddRange(["-c", $"user.email={Email}"]);
        return args;
    }

    public Dictionary<string, string?> Environment()
    {
        var env = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (Method.Kind == SigningOptionKind.SshAgent && !string.IsNullOrEmpty(Method.AgentPipeOrSocket))
            env["SSH_AUTH_SOCK"] = Method.AgentPipeOrSocket;
        return env;
    }

    public bool Equals(SigningSetup? other) =>
        other is not null && Method.Equals(other.Method) && Label == other.Label &&
        Fingerprint == other.Fingerprint && Name == other.Name && Email == other.Email;

    public override bool Equals(object? obj) => Equals(obj as SigningSetup);
    public override int GetHashCode() => HashCode.Combine(Method, Label, Fingerprint, Name, Email);
}

public sealed record SigningOption(
    SigningOptionKind Kind,
    string Title,
    string Detail,
    SigningSetup? Setup,
    bool IsUsable = true)
{
    public string Id => $"{Kind}:{Setup?.Fingerprint ?? "new"}";
}

public sealed class SigningDiscovery
{
    public List<SigningOption> Options { get; } = [];
    public int SmimeCertificatesWithoutTool { get; set; }
    public bool HasSmimesign { get; set; }
    public bool HasGpg { get; set; }
}

public static class Signing
{
    public const string Marker = "commit.gpgsign=true";
    private const string ZadurKeyLabel = "Signatur";

    private static readonly HashSet<string> SigningKeys = new(StringComparer.Ordinal)
    {
        "gpg.format", "gpg.ssh.program", "gpg.x509.program", "gpg.program",
        "user.signingkey", "commit.gpgsign", "tag.gpgsign"
    };

    public static SigningSetup? Current { get; set; }
    public static Action<string>? OnFailure { get; set; }

    public static List<string> StripSigningArguments(IReadOnlyList<string> arguments)
    {
        var result = new List<string>(arguments.Count);
        for (var i = 0; i < arguments.Count; i++)
        {
            if (arguments[i] == "-c" && i + 1 < arguments.Count)
            {
                var eq = arguments[i + 1].IndexOf('=');
                var key = eq > 0 ? arguments[i + 1][..eq] : arguments[i + 1];
                if (SigningKeys.Contains(key))
                {
                    i++;
                    continue;
                }
            }
            result.Add(arguments[i]);
        }
        return result;
    }

    public static string Explain(string stderr)
    {
        var lower = stderr.ToLowerInvariant();
        if (lower.Contains("agent refused") || lower.Contains("communication with agent failed") || lower.Contains("cancel"))
            return "Die Signatur wurde abgelehnt oder abgebrochen (z. B. Windows Hello / Agent).";
        if (lower.Contains("no such file") || lower.Contains("couldn't load") || lower.Contains("could not open"))
            return "Der Schlüssel wurde nicht gefunden.";
        if (lower.Contains("agent") && (lower.Contains("connect") || lower.Contains("not running")))
            return "Der SSH-Agent läuft nicht.";
        if (lower.Contains("no secret key") || lower.Contains("could not find identity") || lower.Contains("no identity"))
            return "Das Zertifikat oder der Schlüssel ist auf diesem PC nicht (mehr) vorhanden.";
        if (lower.Contains("expired"))
            return "Der Schlüssel oder das Zertifikat ist abgelaufen.";

        var lines = stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Join(" ", lines.TakeLast(2));
    }

    public static SigningSetup MakeZadurKey()
    {
        var existing = FindExistingZadurKey();
        if (existing is not null) return ToSetup(existing);
        return ToSetup(SshKey.Create(ZadurKeyLabel));
    }

    private static SshKey? FindExistingZadurKey()
    {
        if (!Directory.Exists(AppPaths.KeysFolder)) return null;
        var prefix = Slug.Make(ZadurKeyLabel) + "-";
        var file = Directory.EnumerateFiles(AppPaths.KeysFolder)
            .Select(Path.GetFileName)
            .OrderBy(n => n, StringComparer.Ordinal)
            .FirstOrDefault(n => n is not null && n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && n.EndsWith("_ed25519", StringComparison.Ordinal));
        if (file is null) return null;
        try { return SshKey.Load(Path.Combine(AppPaths.KeysFolder, file)); }
        catch { return null; }
    }

    private static SigningSetup ToSetup(SshKey key) => new()
    {
        Method = SigningMethod.ZadurKey(key.PrivateKeyPath),
        Label = "Zadur-Schlüssel dieses PCs",
        Fingerprint = key.Fingerprint
    };

    public static Task<SigningDiscovery> DiscoverAsync() => Task.Run(DiscoverNow);

    private static SigningDiscovery DiscoverNow()
    {
        var discovery = new SigningDiscovery();
        var host = Environment.MachineName;

        var existing = FindExistingZadurKey();
        if (existing is not null)
        {
            discovery.Options.Add(new SigningOption(
                SigningOptionKind.ZadurKey,
                "Zadur-Schlüssel dieses PCs",
                existing.Fingerprint,
                ToSetup(existing)));
        }
        else
        {
            discovery.Options.Add(new SigningOption(
                SigningOptionKind.ZadurKey,
                "Zadur-Schlüssel für diesen PC",
                $"wird beim Einrichten angelegt ({host})",
                Setup: null));
        }

        // S/MIME via smimesign or Windows Certificate Store count
        var smimeProg = Tools.SmimesignExecutable;
        if (smimeProg is not null)
        {
            discovery.HasSmimesign = true;
            try
            {
                var res = Tools.Run(smimeProg, ["--list-keys"]);
                foreach (var cert in ParseSmimesignList(res.Text))
                {
                    var detail = $"ausgestellt von {cert.Issuer}";
                    if (cert.ValidUntil is not null)
                        detail += cert.IsExpired ? " · abgelaufen" : $" · gültig bis {cert.ValidUntil.Value:dd.MM.yyyy}";
                    var email = cert.Emails.FirstOrDefault();
                    var setup = new SigningSetup
                    {
                        Method = SigningMethod.Smime(smimeProg, cert.Id),
                        Label = $"S/MIME: {cert.Subject}" + (email is not null ? $" <{email}>" : ""),
                        Fingerprint = cert.Id,
                        Email = email
                    };
                    discovery.Options.Add(new SigningOption(
                        SigningOptionKind.Smime,
                        $"S/MIME: {cert.Subject}" + (email is not null ? $" ({email})" : ""),
                        detail,
                        setup,
                        IsUsable: !cert.IsExpired));
                }
            }
            catch { /* ignore */ }
        }
        else
        {
            discovery.SmimeCertificatesWithoutTool = CountWindowsEmailCertificates();
        }

        // Windows OpenSSH Agent / 1Password SSH agent
        var sshAdd = Tools.SshAddExecutable;
        if (sshAdd is not null)
        {
            var agentCandidates = new List<(string Name, string Sock)>();
            var envSock = Environment.GetEnvironmentVariable("SSH_AUTH_SOCK");
            if (!string.IsNullOrEmpty(envSock))
                agentCandidates.Add(("SSH-Agent", envSock));
            else
                agentCandidates.Add(("Windows SSH-Agent", @"\\.\pipe\openssh-ssh-agent"));

            foreach (var (agentName, sock) in agentCandidates)
            {
                try
                {
                    var env = new Dictionary<string, string?> { ["SSH_AUTH_SOCK"] = sock };
                    var res = Tools.Run(sshAdd, ["-L"], environment: env);
                    if (res.ExitCode != 0) continue;
                    foreach (var rawLine in res.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        var key = SshPublicKey.Parse(rawLine);
                        if (key is null) continue;
                        var comment = string.IsNullOrEmpty(key.Comment) ? key.Fingerprint : key.Comment;
                        var setup = new SigningSetup
                        {
                            Method = SigningMethod.SshAgent(sock, key.Key),
                            Label = $"{agentName}: {comment}",
                            Fingerprint = key.Fingerprint
                        };
                        discovery.Options.Add(new SigningOption(
                            SigningOptionKind.SshAgent,
                            $"{agentName}: {comment}",
                            key.Fingerprint,
                            setup));
                    }
                }
                catch { /* agent not running */ }
            }
        }

        // OpenPGP via Gpg4win / gpg.exe
        var gpgProg = Tools.GpgExecutable;
        if (gpgProg is not null)
        {
            discovery.HasGpg = true;
            try
            {
                var res = Tools.Run(gpgProg, ["--list-secret-keys", "--with-colons", "--fixed-list-mode"]);
                foreach (var key in ParseGpgColons(res.Text))
                {
                    var shortFp = key.Fingerprint.Length > 16 ? key.Fingerprint[^16..] : key.Fingerprint;
                    var detail = $"Schlüssel {shortFp}";
                    if (key.ValidUntil is not null)
                        detail += $" · gültig bis {key.ValidUntil.Value:dd.MM.yyyy}";
                    var setup = new SigningSetup
                    {
                        Method = SigningMethod.OpenPgp(gpgProg, key.Fingerprint),
                        Label = $"OpenPGP: {key.UserId}",
                        Fingerprint = key.Fingerprint
                    };
                    discovery.Options.Add(new SigningOption(
                        SigningOptionKind.OpenPgp,
                        $"OpenPGP: {key.UserId}",
                        detail,
                        setup));
                }
            }
            catch { /* ignore */ }
        }

        return discovery;
    }

    public static async Task<SignatureInfo> ProbeAsync(SigningSetup setup)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"zadur-probe-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var git = new GitClient(tempDir, isRepositoryRoot: false);
            await git.InitRepositoryAsync();
            await File.WriteAllTextAsync(Path.Combine(tempDir, "probe.txt"), "Probe\n", new UTF8Encoding(false));
            await git.RunAsync(["add", "probe.txt"]);

            var args = new List<string> { "-c", "user.name=Zadur", "-c", "user.email=zadur@localhost" };
            args.AddRange(setup.GitArguments());
            args.AddRange(["commit", "--quiet", "-m", "Probe"]);

            var res = await git.RunAsync(args, environment: setup.Environment(), allowedStatus: null, retryUnsigned: false);
            if (res.ExitCode != 0)
                throw new InvalidOperationException($"Die Probe-Signatur hat nicht geklappt: {Explain(res.StdErr)}");

            var knownKeys = new List<SshPublicKey>();
            if (setup.SshPublicKey is { } pk && SshPublicKey.Parse(pk) is { } parsed)
                knownKeys.Add(parsed);

            var sigs = await git.SignaturesOfAsync(["HEAD"], knownKeys);
            var info = sigs.GetValueOrDefault("HEAD") ?? SignatureInfo.Unsigned;
            if (!info.IsSigned)
                throw new InvalidOperationException("Die Probe-Version wurde nicht signiert.");
            return info;
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { /* ignore */ }
        }
    }

    public static async Task<DetachedSignature> SignDetachedAsync(string filePath, SigningSetup setup)
    {
        var name = Path.GetFileName(filePath);
        var input = await File.ReadAllBytesAsync(filePath);

        switch (setup.Method.Kind)
        {
            case SigningOptionKind.ZadurKey:
            case SigningOptionKind.SshAgent:
            {
                var pubLine = setup.SshPublicKey
                    ?? throw new InvalidOperationException("Der öffentliche SSH-Schlüssel fehlt.");
                var key = SshPublicKey.Parse(pubLine)
                    ?? throw new InvalidOperationException("Der öffentliche SSH-Schlüssel ist ungültig.");
                var keygen = Tools.SshKeygenExecutable
                    ?? throw new InvalidOperationException("ssh-keygen wurde nicht gefunden.");

                var tempDir = Path.Combine(Path.GetTempPath(), $"zadur-sign-{Guid.NewGuid():N}");
                Directory.CreateDirectory(tempDir);
                try
                {
                    var copy = Path.Combine(tempDir, name);
                    await File.WriteAllBytesAsync(copy, input);
                    var args = new List<string> { "-Y", "sign", "-n", DetachedSignature.Namespace };
                    if (setup.Method.Kind == SigningOptionKind.ZadurKey)
                    {
                        args.AddRange(["-f", setup.Method.KeyPath!]);
                    }
                    else
                    {
                        var pubFile = Path.Combine(tempDir, "key.pub");
                        await File.WriteAllTextAsync(pubFile, pubLine + "\n", new UTF8Encoding(false));
                        args.AddRange(["-f", pubFile, "-U"]);
                    }
                    args.Add(copy);

                    var res = await Tools.RunAsync(keygen, args, environment: setup.Environment());
                    var sigFile = copy + ".sig";
                    if (res.ExitCode != 0 || !File.Exists(sigFile))
                        throw new InvalidOperationException(Explain(res.StdErr));

                    return DetachedSignature.FromSsh(await File.ReadAllBytesAsync(sigFile), name, key);
                }
                finally
                {
                    try { Directory.Delete(tempDir, recursive: true); } catch { /* ignore */ }
                }
            }

            case SigningOptionKind.Smime:
            {
                var res = await Tools.RunAsync(setup.Method.Program!, ["--detach-sign", "--armor", "-u", setup.Method.CertificateOrKeyId!], input: input);
                if (res.ExitCode != 0)
                    throw new InvalidOperationException(Explain(res.StdErr));
                var b64 = string.Concat(res.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                    .Where(l => !l.StartsWith("-----", StringComparison.Ordinal)));
                var der = Convert.FromBase64String(b64);
                var instr =
                    $"Die Signatur (S/MIME-Zertifikat {setup.Label.Replace("S/MIME: ", "", StringComparison.Ordinal)}):\n" +
                    $"     openssl smime -verify -binary -inform DER -in \"{name}.p7s\" -content \"{name}\" -purpose any > NUL\n" +
                    "   Es muss „Verification successful“ erscheinen.";
                return new DetachedSignature([(name + ".p7s", der)], instr);
            }

            case SigningOptionKind.OpenPgp:
            {
                var prog = setup.Method.Program!;
                var id = setup.Method.CertificateOrKeyId!;
                var signed = await Tools.RunAsync(prog, ["--detach-sign", "--armor", "-u", id, "--output", "-", filePath]);
                if (signed.ExitCode != 0 || signed.StdOut.Length == 0)
                    throw new InvalidOperationException(Explain(signed.StdErr));
                var exported = await Tools.RunAsync(prog, ["--export", "--armor", id]);
                var instr =
                    $"Die Signatur (OpenPGP-Schlüssel {setup.Fingerprint}):\n" +
                    "     gpg --import \"Schlüssel.asc\"\n" +
                    $"     gpg --verify \"{name}.asc\" \"{name}\"\n" +
                    "   Es muss „Good signature“ bzw. „Korrekte Signatur“ erscheinen.";
                return new DetachedSignature([(name + ".asc", signed.StdOut), ("Schlüssel.asc", exported.StdOut)], instr);
            }

            default:
                throw new InvalidOperationException("Unbekannte Signaturmethode.");
        }
    }

    public sealed record SmimeCert(string Id, string Subject, string Issuer, List<string> Emails, DateTimeOffset? ValidUntil)
    {
        public bool IsExpired => ValidUntil is not null && ValidUntil.Value < DateTimeOffset.UtcNow;
    }

    public sealed record GpgKeyInfo(string Fingerprint, string UserId, DateTimeOffset? ValidUntil);

    public static List<SmimeCert> ParseSmimesignList(string text)
    {
        var list = new List<SmimeCert>();
        foreach (var block in text.Replace("\r\n", "\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var line in block.Split('\n'))
            {
                var colon = line.IndexOf(':');
                if (colon <= 0) continue;
                fields[line[..colon].Trim()] = line[(colon + 1)..].Trim();
            }
            if (!fields.TryGetValue("ID", out var id) || string.IsNullOrEmpty(id)) continue;

            DateTimeOffset? until = null;
            if (fields.TryGetValue("Validity", out var val))
            {
                var end = val.Split(" - ").LastOrDefault()?.Trim();
                if (end is not null && DateTimeOffset.TryParseExact(end, "yyyy-MM-dd HH:mm:ss zzz 'UTC'",
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
                    until = dt;
            }

            var emails = fields.GetValueOrDefault("Emails", string.Empty)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();

            list.Add(new SmimeCert(
                id,
                CommonName(fields.GetValueOrDefault("Subject", string.Empty)),
                CommonName(fields.GetValueOrDefault("Issuer", string.Empty)),
                emails,
                until));
        }
        return list;
    }

    public static List<GpgKeyInfo> ParseGpgColons(string text)
    {
        var list = new List<GpgKeyInfo>();
        bool usable = false;
        DateTimeOffset? expires = null;
        string? fpr = null;
        string? uid = null;
        bool active = false;

        void Flush()
        {
            if (active && usable && !string.IsNullOrEmpty(fpr))
                list.Add(new GpgKeyInfo(fpr, uid ?? fpr, expires));
        }

        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var f = raw.Split(':');
            if (f.Length == 0) continue;
            switch (f[0])
            {
                case "sec":
                    Flush();
                    var validity = f.Length > 1 ? f[1] : "";
                    var caps = f.Length > 11 ? f[11] : "";
                    usable = validity is not ("e" or "r" or "d" or "i") && caps.Contains('S');
                    expires = f.Length > 6 && long.TryParse(f[6], out var unix)
                        ? DateTimeOffset.FromUnixTimeSeconds(unix) : null;
                    fpr = null;
                    uid = null;
                    active = true;
                    break;
                case "fpr" when active && fpr is null && f.Length > 9:
                    fpr = f[9];
                    break;
                case "uid" when active && uid is null && f.Length > 9:
                    uid = f[9].Replace("\\x3a", ":", StringComparison.Ordinal);
                    break;
            }
        }
        Flush();
        return list;
    }

    private static string CommonName(string dn)
    {
        foreach (var part in dn.Split(','))
        {
            var t = part.Trim();
            if (t.StartsWith("CN=", StringComparison.OrdinalIgnoreCase))
                return t[3..];
        }
        return dn;
    }

    private static int CountWindowsEmailCertificates()
    {
        if (!OperatingSystem.IsWindows()) return 0;
        try
        {
            using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
            store.Open(OpenFlags.ReadOnly);
            return store.Certificates.Count(c =>
                c.HasPrivateKey && !string.IsNullOrWhiteSpace(c.GetNameInfo(X509NameType.EmailName, forIssuer: false)));
        }
        catch
        {
            return 0;
        }
    }
}
