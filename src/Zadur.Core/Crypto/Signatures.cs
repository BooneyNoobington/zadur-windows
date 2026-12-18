using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Zadur.Core.Crypto;

public enum SignatureState
{
    Good,
    UnknownKey,
    Expired,
    Bad,
    CannotCheck,
    Unsigned
}

public sealed record SignatureInfo(SignatureState State, string Key, string Signer)
{
    public static readonly SignatureInfo Unsigned = new(SignatureState.Unsigned, string.Empty, string.Empty);

    public bool IsSigned => State != SignatureState.Unsigned;

    public static SignatureState FromGitCode(string code) => code switch
    {
        "G" => SignatureState.Good,
        "U" => SignatureState.UnknownKey,
        "X" or "Y" or "R" => SignatureState.Expired,
        "B" => SignatureState.Bad,
        "E" => SignatureState.CannotCheck,
        _ => SignatureState.Unsigned
    };

    public static SignatureInfo Verify(
        string armored,
        byte[] payload,
        IReadOnlyList<SshPublicKey> knownKeys,
        DateTimeOffset? date = null,
        IReadOnlyList<byte[]>? customAnchors = null)
    {
        if (armored.Contains("-----BEGIN SSH SIGNATURE-----", StringComparison.Ordinal))
        {
            var sig = SshSignature.Parse(armored);
            if (sig is null)
                return new SignatureInfo(SignatureState.Bad, string.Empty, string.Empty);

            var valid = sig.Verify(payload, SshSignature.GitNamespace);
            if (valid is null)
                return new SignatureInfo(SignatureState.CannotCheck, sig.Key.Fingerprint, string.Empty);
            if (!valid.Value)
                return new SignatureInfo(SignatureState.Bad, sig.Key.Fingerprint, string.Empty);

            var known = knownKeys.Any(k => k.Blob.AsSpan().SequenceEqual(sig.Key.Blob));
            return new SignatureInfo(known ? SignatureState.Good : SignatureState.UnknownKey, sig.Key.Fingerprint, string.Empty);
        }

        if (armored.Contains("-----BEGIN SIGNED MESSAGE-----", StringComparison.Ordinal) ||
            armored.Contains("-----BEGIN PKCS7-----", StringComparison.Ordinal) ||
            armored.Contains("-----BEGIN CMS-----", StringComparison.Ordinal))
        {
            try
            {
                var lines = armored.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                    .Where(l => !l.StartsWith("-----", StringComparison.Ordinal));
                var der = Convert.FromBase64String(string.Concat(lines));
                var cms = CmsSignature.Parse(der);
                if (cms.Signers.Count == 0)
                    return new SignatureInfo(SignatureState.Bad, string.Empty, string.Empty);

                // S/MIME commit signatures NEVER allow SHA-1
                var leafDer = cms.VerifySigner(cms.Signers[0], payload, allowsSha1: false);
                var sha1Hex = Convert.ToHexString(SHA1.HashData(leafDer)).ToLowerInvariant();
                using var cert = X509CertificateLoader.LoadCertificate(leafDer);
                var signerName = cert.GetNameInfo(X509NameType.SimpleName, forIssuer: false);

                var (trustedNow, _, _) = cms.EvaluateTrust(leafDer, verifyTime: null, requireTimeStampingEku: false, customAnchors);
                if (trustedNow)
                    return new SignatureInfo(SignatureState.Good, sha1Hex, signerName);

                if (date is not null)
                {
                    var (trustedThen, _, _) = cms.EvaluateTrust(leafDer, verifyTime: date, requireTimeStampingEku: false, customAnchors);
                    if (trustedThen)
                        return new SignatureInfo(SignatureState.Expired, sha1Hex, signerName);
                }

                return new SignatureInfo(SignatureState.UnknownKey, sha1Hex, signerName);
            }
            catch (CmsException ex) when (ex.Kind is CmsProblemKind.Unsupported or CmsProblemKind.NoCertificate)
            {
                return new SignatureInfo(SignatureState.CannotCheck, string.Empty, string.Empty);
            }
            catch
            {
                return new SignatureInfo(SignatureState.Bad, string.Empty, string.Empty);
            }
        }

        // OpenPGP or unknown format: verified via git/gpg when available
        return new SignatureInfo(SignatureState.CannotCheck, string.Empty, string.Empty);
    }

    public string Describe(IReadOnlyDictionary<string, string>? labels = null)
    {
        var who = !string.IsNullOrWhiteSpace(Signer)
            ? Signer
            : (labels is not null && labels.TryGetValue(Key, out var lbl) && !string.IsNullOrWhiteSpace(lbl) ? lbl : Key);

        return State switch
        {
            SignatureState.Good => string.IsNullOrEmpty(who) ? "Gültig signiert" : $"Gültig signiert ({who})",
            SignatureState.UnknownKey => string.IsNullOrEmpty(who) ? "Signiert mit unbekanntem Schlüssel" : $"Signiert mit unbekanntem Schlüssel ({who})",
            SignatureState.Expired => "Signatur mit abgelaufenem Schlüssel/Zertifikat",
            SignatureState.Bad => "Ungültige Signatur – möglicherweise nach dem Signieren verändert",
            SignatureState.CannotCheck => "Signiert (Prüfung auf diesem Gerät nicht möglich)",
            _ => "Nicht signiert"
        };
    }
}

public sealed class BookSigners(string bookDir)
{
    public const string Folder = "signers";
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    public sealed record Signer(SshPublicKey Key, string Label)
    {
        public string Fingerprint => Key.Fingerprint;
        public string PublicKey => Key.Key;
    }

    public string FolderPath => Path.Combine(bookDir, Folder);

    public List<Signer> All()
    {
        if (!Directory.Exists(FolderPath))
            return [];

        var list = new List<Signer>();
        foreach (var file in Directory.EnumerateFiles(FolderPath, "*.pub").OrderBy(p => p, StringComparer.Ordinal))
        {
            var line = File.ReadAllText(file, Encoding.UTF8).Trim();
            var key = SshPublicKey.Parse(line);
            if (key is not null)
                list.Add(new Signer(key, string.IsNullOrEmpty(key.Comment) ? key.Fingerprint : key.Comment));
        }
        return list;
    }

    public bool Add(SshPublicKey key, string label)
    {
        var existing = All();
        if (existing.Any(s => s.Key.Blob.AsSpan().SequenceEqual(key.Blob)))
            return false;

        Directory.CreateDirectory(FolderPath);
        var fp = key.Fingerprint;
        if (fp.StartsWith("SHA256:", StringComparison.Ordinal))
            fp = fp["SHA256:".Length..];
        var safe = fp.Replace('/', '_').Replace('+', '-');
        if (safe.Length > 24) safe = safe[..24];

        var cleanLabel = label.Replace("\r", " ").Replace("\n", " ").Trim();
        var content = string.IsNullOrEmpty(cleanLabel) ? $"{key.Key}\n" : $"{key.Key} {cleanLabel}\n";
        File.WriteAllText(Path.Combine(FolderPath, safe + ".pub"), content, Utf8NoBom);
        return true;
    }
}

public sealed record DetachedSignature(List<(string Name, byte[] Data)> Files, string Instructions)
{
    /// <summary>
    /// Immutable namespace used since Stet 1.0 so historical proofs continue verifying.
    /// </summary>
    public const string Namespace = "stet-nachweis";

    public static DetachedSignature FromSsh(byte[] sshSignatureBytes, string targetFileName, SshPublicKey key)
    {
        var utf8 = new UTF8Encoding(false);
        var files = new List<(string, byte[])>
        {
            (targetFileName + ".sig", sshSignatureBytes),
            ("Schlüssel.pub", utf8.GetBytes(key.Line + "\n")),
            ("Schlüssel.allowed_signers", utf8.GetBytes($"autor {key.Line}\n"))
        };
        var instructions =
            $"Die Signatur (SSH-Schlüssel {key.Fingerprint}):\n" +
            $"     ssh-keygen -Y verify -f \"Schlüssel.allowed_signers\" -I autor -n {Namespace} -s \"{targetFileName}.sig\" < \"{targetFileName}\"\n" +
            "   (In PowerShell: Get-Content -Raw -Encoding Byte \"" + targetFileName + "\" oder cmd.exe verwenden.)\n" +
            "   Es muss „Good … signature for autor“ erscheinen.";
        return new DetachedSignature(files, instructions);
    }
}
