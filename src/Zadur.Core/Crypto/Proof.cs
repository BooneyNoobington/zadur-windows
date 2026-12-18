using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Zadur.Core.Crypto;

public static class Proof
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    public sealed record Source(string Title, List<string> Authors, BookStamps Stamps);

    public sealed record Signer(string Label, Func<string, Task<DetachedSignature>> SignFileAsync);

    public static async Task<string> WriteVersionAsync(
        string commit,
        Source source,
        IReadOnlyList<StampRecord> stamps,
        Signer? signer,
        SignatureInfo? versionSignature,
        string destinationDir,
        IReadOnlyList<byte[]>? customAnchors = null)
    {
        var receipt = await source.Stamps.BuildReceiptAsync(commit, Receipt.Header);
        var matching = stamps.Where(s => s.Kind == StampKind.Version && s.Digest.AsSpan().SequenceEqual(receipt.Digest)).ToList();
        if (matching.Count == 0)
        {
            // Stet 1.0 receipt compatibility fallback
            var legacy = await source.Stamps.BuildReceiptAsync(commit, Receipt.LegacyHeader);
            var legacyMatches = stamps.Where(s => s.Kind == StampKind.Version && s.Digest.AsSpan().SequenceEqual(legacy.Digest)).ToList();
            if (legacyMatches.Count > 0)
            {
                receipt = legacy;
                matching = legacyMatches;
            }
        }

        Directory.CreateDirectory(destinationDir);
        var bookSubdir = Path.Combine(destinationDir, "Buch");
        await source.Stamps.WriteVersionFilesAsync(receipt.Commit, bookSubdir);

        var receiptPath = Path.Combine(destinationDir, "Beleg.txt");
        await File.WriteAllBytesAsync(receiptPath, receipt.Data);

        DetachedSignature? detached = null;
        if (signer is not null)
        {
            detached = await signer.SignFileAsync(receiptPath);
            foreach (var (name, data) in detached.Files)
                await File.WriteAllBytesAsync(Path.Combine(destinationDir, name), data);
        }

        var stampEntries = await WriteStampsAsync(matching, destinationDir, customAnchors);
        var readme = RenderReadme(
            source,
            targetFile: "Beleg.txt",
            digestHex: Convert.ToHexString(receipt.Digest).ToLowerInvariant(),
            commit: receipt.Commit,
            isVersion: true,
            stampEntries,
            detached,
            versionSignature);

        await File.WriteAllTextAsync(Path.Combine(destinationDir, "LIESMICH.txt"), readme, Utf8NoBom);
        return destinationDir;
    }

    public static async Task<string> WriteFileAsync(
        string filePath,
        Source source,
        IReadOnlyList<StampRecord> stamps,
        Signer? signer,
        string destinationDir,
        IReadOnlyList<byte[]>? customAnchors = null)
    {
        Directory.CreateDirectory(destinationDir);
        var fileName = Path.GetFileName(filePath);
        var copiedFile = Path.Combine(destinationDir, fileName);
        var bytes = await File.ReadAllBytesAsync(filePath);
        var digest = SHA256.HashData(bytes);
        await File.WriteAllBytesAsync(copiedFile, bytes);

        var matching = stamps.Where(s => s.Kind == StampKind.File && s.Digest.AsSpan().SequenceEqual(digest)).ToList();
        DetachedSignature? detached = null;
        if (signer is not null)
        {
            detached = await signer.SignFileAsync(copiedFile);
            foreach (var (name, data) in detached.Files)
                await File.WriteAllBytesAsync(Path.Combine(destinationDir, name), data);
        }

        var stampEntries = await WriteStampsAsync(matching, destinationDir, customAnchors);
        var readme = RenderReadme(
            source,
            targetFile: fileName,
            digestHex: Convert.ToHexString(digest).ToLowerInvariant(),
            commit: matching.FirstOrDefault()?.Commit,
            isVersion: false,
            stampEntries,
            detached,
            versionSignature: null);

        await File.WriteAllTextAsync(Path.Combine(destinationDir, "LIESMICH.txt"), readme, Utf8NoBom);
        return destinationDir;
    }

    private sealed record WrittenStamp(
        string Authority,
        string TsrName,
        string PemName,
        TimestampVerification? Verification,
        StampRecord Record);

    private static async Task<List<WrittenStamp>> WriteStampsAsync(
        List<StampRecord> stamps,
        string destinationDir,
        IReadOnlyList<byte[]>? customAnchors)
    {
        var written = new List<WrittenStamp>();
        var usedListNames = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var stamp in stamps)
        {
            var baseSafe = SanitizeAuthorityFileName(stamp.Authority);
            var baseList = SafeUntrustedListName(baseSafe);

            var count = usedListNames.GetValueOrDefault(baseList) + 1;
            usedListNames[baseList] = count;

            var suffix = count == 1 ? string.Empty : $" {count}";
            var listSuffix = count == 1 ? string.Empty : $"-{count}";
            var tsrName = $"Zeitstempel – {baseSafe}{suffix}.tsr";
            var pemName = $"Zertifikate-{baseList}{listSuffix}.pem";

            await File.WriteAllBytesAsync(Path.Combine(destinationDir, tsrName), stamp.Response);

            TimestampVerification? ver = null;
            try
            {
                ver = stamp.Verify(customAnchors);
                var certs = ver.EmbeddedDer.Count > 0 ? ver.EmbeddedDer : ver.ChainDer;
                if (certs.Count > 0)
                    await File.WriteAllTextAsync(Path.Combine(destinationDir, pemName), Rfc3161.ToPem(certs), Utf8NoBom);
            }
            catch
            {
                // Keep raw .tsr even if verification throws
            }

            written.Add(new WrittenStamp(stamp.Authority, tsrName, pemName, ver, stamp));
        }

        return written;
    }

    private static string RenderReadme(
        Source source,
        string targetFile,
        string digestHex,
        string? commit,
        bool isVersion,
        List<WrittenStamp> stamps,
        DetachedSignature? detached,
        SignatureInfo? versionSignature)
    {
        var sb = new StringBuilder();
        sb.Append($"NACHWEIS FÜR „{source.Title}“\n");
        if (source.Authors.Count > 0)
            sb.Append($"Autor:in: {string.Join(", ", source.Authors)}\n");
        if (!string.IsNullOrEmpty(commit))
            sb.Append($"Fassung (Git-Commit): {commit}\n");
        sb.Append($"SHA-256 von {targetFile}: {digestHex}\n");
        if (versionSignature is { IsSigned: true })
            sb.Append($"Signatur der Fassung: {versionSignature.Describe()}\n");
        sb.Append('\n');

        sb.Append("WAS DIESER ORDNER BEWEIST\n");
        sb.Append(isVersion
            ? "Dieser Ordner enthält alle Dateien des Buchs zum oben genannten Stand (im Unterordner Buch/), eine Prüfsummenliste (Beleg.txt) sowie kryptografische Zeitstempel bzw. Signaturen.\n"
            : $"Dieser Ordner enthält die exportierte Datei „{targetFile}“ sowie kryptografische Zeitstempel bzw. Signaturen über deren exakte SHA-256-Prüfsumme.\n");
        sb.Append("Die Echtheit lässt sich unabhängig von Zadur mit Standard-Werkzeugen prüfen.\n\n");

        var step = 1;
        if (isVersion)
        {
            sb.Append($"{step++}. PRÜFSUMMEN DER BUCHDATEIEN PRÜFEN\n");
            sb.Append("   macOS / Linux:\n");
            sb.Append("     cd Buch && shasum -a 256 -c ../Beleg.txt\n");
            sb.Append("   Windows (PowerShell):\n");
            sb.Append("     Get-Content Beleg.txt | Select-String '^[0-9a-f]{64}  ' | ForEach-Object {\n");
            sb.Append("       $h, $p = $_.Line -split '  ', 2\n");
            sb.Append("       $actual = (Get-FileHash (Join-Path Buch $p) -Algorithm SHA256).Hash.ToLower()\n");
            sb.Append("       if ($actual -eq $h) { \"OK: $p\" } else { \"FEHLER: $p\" }\n");
            sb.Append("     }\n\n");
        }

        if (stamps.Count > 0)
        {
            sb.Append($"{step++}. ZEITSTEMPEL PRÜFEN (RFC 3161)\n");
            foreach (var st in stamps)
            {
                var localTime = st.Record.Time.ToLocalTime();
                var timeStr = localTime.ToString("dddd, d. MMMM yyyy, HH:mm:ss 'Uhr' (zzz)", German);
                sb.Append($"   • {st.Authority} — {timeStr}\n");
                if (st.Verification is not null)
                {
                    sb.Append($"     Seriennummer: {st.Verification.SerialHex}\n");
                    sb.Append($"     Aussteller:   {st.Verification.SignerName}\n");
                    if (st.Verification.ChainDer.Count > 0)
                    {
                        var rootFp = FormatFingerprint(SHA256.HashData(st.Verification.ChainDer[^1]));
                        sb.Append($"     Wurzel-SHA256: {rootFp}\n");
                    }
                }
                sb.Append($"     openssl ts -verify -data \"{targetFile}\" -in \"{st.TsrName}\" -untrusted \"{st.PemName}\"\n");
                sb.Append("     (Auf macOS ggf. -CAfile /etc/ssl/cert.pem und aktuelles OpenSSL statt LibreSSL verwenden.)\n\n");
            }
        }

        if (detached is not null)
        {
            sb.Append($"{step++}. SIGNATUR PRÜFEN\n");
            sb.Append(detached.Instructions).Append("\n\n");
        }

        sb.Append("Erstellt mit Zadur für Windows.\n");
        return sb.ToString();
    }

    public static string SanitizeAuthorityFileName(string name)
    {
        var sb = new StringBuilder();
        foreach (var ch in name.Trim())
        {
            if ("/\\:\"$!`*?<>|".Contains(ch) || char.IsControl(ch))
                sb.Append('-');
            else
                sb.Append(ch);
        }
        var s = sb.ToString().Trim();
        return string.IsNullOrEmpty(s) ? "Dienst" : s;
    }

    /// <summary>
    /// No spaces or commas: OpenSSL's `-untrusted` splits arguments on both.
    /// </summary>
    public static string SafeUntrustedListName(string safeName)
    {
        var parts = Regex.Split(safeName, @"[\s,]+").Where(p => !string.IsNullOrEmpty(p));
        var joined = string.Join("-", parts);
        return string.IsNullOrEmpty(joined) ? "Dienst" : joined;
    }

    private static string FormatFingerprint(byte[] hash) =>
        string.Join(":", hash.Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));
}
