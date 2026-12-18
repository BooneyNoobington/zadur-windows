using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Zadur.Core.Crypto;

public sealed record TimestampAuthority(string Name, string Url)
{
    public string Id => Url;

    public static readonly IReadOnlyList<TimestampAuthority> Defaults =
    [
        new("DigiCert", "http://timestamp.digicert.com"),
        new("Sectigo", "http://timestamp.sectigo.com")
    ];
}

public sealed class TimestampException(string message) : Exception(message);

public sealed record TrustedTimestamp(string Authority, byte[] Response, DateTimeOffset Time, byte[] Digest);

public sealed record TimestampVerification(
    DateTimeOffset Time,
    byte[] Digest,
    string SerialHex,
    string PolicyOid,
    byte[]? Nonce,
    string SignerName,
    bool Trusted,
    string? TrustProblem,
    List<byte[]> ChainDer,
    List<byte[]> EmbeddedDer);

public static class Rfc3161
{
    public const string OidTstInfo = "1.2.840.113549.1.9.16.1.4";

    public static byte[] BuildRequest(byte[] sha256Digest, byte[] nonce)
    {
        if (sha256Digest.Length != 32)
            throw new ArgumentException("SHA-256-Digest muss 32 Bytes lang sein.", nameof(sha256Digest));

        var algId = DerUtil.Sequence(DerUtil.Oid(CmsSignature.OidSha256), DerUtil.Null());
        var imprint = DerUtil.Sequence(algId, DerUtil.OctetString(sha256Digest));
        return DerUtil.Sequence(
            DerUtil.Integer(1),
            imprint,
            DerUtil.UnsignedInteger(nonce),
            DerUtil.Boolean(true));
    }

    public static byte[] GenerateNonce()
    {
        var nonce = new byte[8];
        RandomNumberGenerator.Fill(nonce);
        nonce[0] = (byte)((nonce[0] & 0x7F) | 0x01); // strictly positive, non-zero MSB
        return nonce;
    }

    public static TimestampVerification Verify(byte[] responseDer, IReadOnlyList<byte[]>? customAnchors = null)
    {
        var respNode = DerUtil.Parse(responseDer);
        if (respNode.Tag != 0x30)
            throw new TimestampException("Zeitstempel-Antwort ist keine SEQUENCE.");

        var respKids = respNode.Children();
        if (respKids.Count < 1 || respKids[0].Tag != 0x30)
            throw new TimestampException("PKIStatusInfo fehlt in Zeitstempel-Antwort.");

        var statusKids = respKids[0].Children();
        var status = DerUtil.IntegerValue(statusKids[0]);
        if (status is not (0 or 1))
            throw new TimestampException($"Der Zeitstempeldienst hat die Anfrage abgelehnt (Status {status}).");

        if (respKids.Count < 2)
            throw new TimestampException("Zeitstempel-Token fehlt in der Antwort.");

        var tokenDer = respKids[1].Encoded;
        var cms = CmsSignature.Parse(tokenDer);
        if (cms.ContentType != OidTstInfo)
            throw new TimestampException("Zeitstempel-Token enthält kein TSTInfo.");
        if (cms.Signers.Count != 1)
            throw new TimestampException("Zeitstempel-Token muss genau einen Signierer enthalten.");

        // RFC 3161 timestamps allow SHA-1 (matches Apple CMSDecoder & OpenSSL)
        var leafCertDer = cms.VerifySigner(cms.Signers[0], detachedPayload: null, allowsSha1: true);
        var tst = ParseTstInfo(cms.Content ?? throw new TimestampException("TSTInfo-Inhalt fehlt."));

        var (trusted, trustProblem, chain) = cms.EvaluateTrust(
            leafCertDer,
            verifyTime: tst.Time,
            requireTimeStampingEku: true,
            customAnchors: customAnchors);

        using var leaf = X509CertificateLoader.LoadCertificate(leafCertDer);
        var signerName = leaf.GetNameInfo(X509NameType.SimpleName, forIssuer: false);
        if (string.IsNullOrWhiteSpace(signerName)) signerName = leaf.Subject;

        return new TimestampVerification(
            tst.Time,
            tst.Digest,
            tst.SerialHex,
            tst.PolicyOid,
            tst.Nonce,
            signerName,
            trusted,
            trustProblem,
            chain,
            cms.CertificatesDer);
    }

    private sealed record TstInfoData(DateTimeOffset Time, byte[] Digest, string SerialHex, string PolicyOid, byte[]? Nonce);

    private static TstInfoData ParseTstInfo(byte[] der)
    {
        var root = DerUtil.Parse(der);
        if (root.Tag != 0x30)
            throw new TimestampException("TSTInfo ist keine SEQUENCE.");

        var kids = root.Children();
        if (kids.Count < 5)
            throw new TimestampException("TSTInfo unvollständig.");

        // 0: version, 1: policy, 2: messageImprint, 3: serialNumber, 4: genTime
        var policy = DerUtil.OidString(kids[1].Content);
        var imprintKids = kids[2].Children();
        if (imprintKids.Count != 2)
            throw new TimestampException("MessageImprint ungültig.");

        var hashOid = CmsSignature.ReadAlgorithmOid(imprintKids[0]);
        if (hashOid != CmsSignature.OidSha256)
            throw new TimestampException($"Unerwarteter Hash im Zeitstempel: {hashOid}");

        var digest = imprintKids[1].Content;
        var serialHex = Convert.ToHexString(kids[3].Content).ToLowerInvariant();
        var genTime = DerUtil.GeneralizedTime(kids[4]);

        byte[]? nonce = null;
        for (var i = 5; i < kids.Count; i++)
        {
            if (kids[i].Tag == 0x02) // first INTEGER after genTime is nonce
            {
                var raw = kids[i].Content;
                var start = 0;
                while (start < raw.Length && raw[start] == 0) start++;
                nonce = raw[start..];
                break;
            }
        }

        return new TstInfoData(genTime, digest, serialHex, policy, nonce);
    }

    public static string ToPem(IEnumerable<byte[]> certificatesDer)
    {
        var sb = new StringBuilder();
        foreach (var der in certificatesDer)
        {
            sb.Append("-----BEGIN CERTIFICATE-----\n");
            var b64 = Convert.ToBase64String(der);
            for (var i = 0; i < b64.Length; i += 64)
                sb.Append(b64, i, Math.Min(64, b64.Length - i)).Append('\n');
            sb.Append("-----END CERTIFICATE-----\n");
        }
        return sb.ToString();
    }
}

public sealed class TimestampClient
{
    public delegate Task<byte[]> TransportFunc(Uri uri, byte[] requestDer, CancellationToken ct);

    private static readonly HttpClient SharedHttp = new()
    {
        Timeout = TimeSpan.FromSeconds(20)
    };

    private readonly TransportFunc _transport;
    private readonly IReadOnlyList<byte[]>? _anchors;

    public TimestampClient(TransportFunc? transport = null, IReadOnlyList<byte[]>? customAnchors = null)
    {
        _transport = transport ?? HttpTransportAsync;
        _anchors = customAnchors;
    }

    public async Task<TrustedTimestamp> StampAsync(byte[] sha256Digest, TimestampAuthority authority, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(authority.Url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new TimestampException($"Ungültige Adresse für Zeitstempeldienst „{authority.Name}“: {authority.Url}");
        }

        var nonce = Rfc3161.GenerateNonce();
        var req = Rfc3161.BuildRequest(sha256Digest, nonce);

        byte[] resp;
        try
        {
            resp = await _transport(uri, req, ct);
        }
        catch (Exception ex) when (ex is not TimestampException)
        {
            throw new TimestampException($"Zeitstempeldienst „{authority.Name}“ nicht erreichbar: {ex.Message}");
        }

        var verification = Rfc3161.Verify(resp, _anchors);
        if (!verification.Digest.AsSpan().SequenceEqual(sha256Digest))
            throw new TimestampException($"Die Prüfsumme von „{authority.Name}“ passt nicht zur Anfrage.");
        if (verification.Nonce is not null && !verification.Nonce.AsSpan().SequenceEqual(nonce))
            throw new TimestampException($"Die Nonce von „{authority.Name}“ passt nicht zur Anfrage.");

        return new TrustedTimestamp(authority.Name, resp, verification.Time, sha256Digest);
    }

    public static async Task<byte[]> HttpTransportAsync(Uri uri, byte[] requestDer, CancellationToken ct)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, uri);
        message.Content = new ByteArrayContent(requestDer);
        message.Content.Headers.ContentType = new MediaTypeHeaderValue("application/timestamp-query");
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/timestamp-reply"));
        message.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };

        using var response = await SharedHttp.SendAsync(message, ct);
        if ((int)response.StatusCode != 200)
            throw new TimestampException($"HTTP-Fehler {(int)response.StatusCode} vom Zeitstempeldienst.");

        return await response.Content.ReadAsByteArrayAsync(ct);
    }
}
