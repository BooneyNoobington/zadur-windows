using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Zadur.Core.Crypto;

public enum CmsProblemKind
{
    Malformed,
    NoCertificate,
    Unsupported,
    Mismatch
}

public sealed class CmsException(CmsProblemKind kind, string message) : Exception(message)
{
    public CmsProblemKind Kind { get; } = kind;
}

/// <summary>
/// RFC 5652 / RFC 5035 CMS SignedData verifier using DerUtil + .NET X509Certificate2/X509Chain.
/// Matches ZadurKit's CMSSignature.swift: ESS certificate binding, SHA-1 restriction, offline trust checks.
/// </summary>
public sealed class CmsSignature
{
    public const string OidSignedData = "1.2.840.113549.1.7.2";
    public const string OidContentType = "1.2.840.113549.1.9.3";
    public const string OidMessageDigest = "1.2.840.113549.1.9.4";
    public const string OidSigningCert = "1.2.840.113549.1.9.16.2.12";
    public const string OidSigningCertV2 = "1.2.840.113549.1.9.16.2.47";
    public const string OidTimeStampingEku = "1.3.6.1.5.5.7.3.8";
    public const string OidSubjectKeyId = "2.5.29.14";

    public const string OidSha1 = "1.3.14.3.2.26";
    public const string OidSha256 = "2.16.840.1.101.3.4.2.1";
    public const string OidSha384 = "2.16.840.1.101.3.4.2.2";
    public const string OidSha512 = "2.16.840.1.101.3.4.2.3";

    public sealed record SignerInfo(
        DerNode SignerId,
        string DigestAlgorithm,
        byte[]? SignedAttrsEncodedAsSet,
        Dictionary<string, DerNode> SignedAttributes,
        string SignatureAlgorithm,
        DerNode SignatureAlgorithmNode,
        byte[] Signature);

    public string ContentType { get; }
    public byte[]? Content { get; }
    public List<byte[]> CertificatesDer { get; }
    public List<SignerInfo> Signers { get; }

    private CmsSignature(string contentType, byte[]? content, List<byte[]> certs, List<SignerInfo> signers)
    {
        ContentType = contentType;
        Content = content;
        CertificatesDer = certs;
        Signers = signers;
    }

    public static CmsSignature Parse(byte[] der)
    {
        DerNode contentInfo;
        try { contentInfo = DerUtil.Parse(der); }
        catch (DerException ex) { throw new CmsException(CmsProblemKind.Malformed, ex.Message); }

        if (contentInfo.Tag != 0x30)
            throw new CmsException(CmsProblemKind.Malformed, "CMS ContentInfo ist keine SEQUENCE.");

        var ciChildren = contentInfo.Children();
        if (ciChildren.Count < 2 || ciChildren[0].Tag != 0x06 || ciChildren[1].Tag != 0xA0)
            throw new CmsException(CmsProblemKind.Malformed, "CMS ContentInfo unvollständig.");

        if (DerUtil.OidString(ciChildren[0].Content) != OidSignedData)
            throw new CmsException(CmsProblemKind.Unsupported, "CMS-Inhalt ist kein SignedData.");

        var signedDataNodes = ciChildren[1].Children();
        if (signedDataNodes.Count != 1 || signedDataNodes[0].Tag != 0x30)
            throw new CmsException(CmsProblemKind.Malformed, "CMS SignedData ungültig.");

        var sd = signedDataNodes[0].Children();
        if (sd.Count < 4)
            throw new CmsException(CmsProblemKind.Malformed, "CMS SignedData unvollständig.");

        // sd[0] = version, sd[1] = digestAlgorithms, sd[2] = encapContentInfo
        var eci = sd[2].Children();
        if (eci.Count < 1 || eci[0].Tag != 0x06)
            throw new CmsException(CmsProblemKind.Malformed, "encapContentInfo ungültig.");

        var contentType = DerUtil.OidString(eci[0].Content);
        byte[]? content = null;
        if (eci.Count >= 2 && eci[1].Tag == 0xA0)
        {
            var inner = eci[1].Children();
            if (inner.Count == 1)
                content = ReadOctetString(inner[0]);
        }

        var certs = new List<byte[]>();
        DerNode? signerInfosNode = null;
        for (var i = 3; i < sd.Count; i++)
        {
            var node = sd[i];
            if (node.Tag == 0xA0) // certificates [0] IMPLICIT
            {
                foreach (var c in node.Children())
                {
                    if (c.Tag == 0x30)
                        certs.Add(c.Encoded);
                }
            }
            else if (node.Tag == 0x31) // signerInfos SET
            {
                signerInfosNode = node;
            }
        }

        if (signerInfosNode is null)
            throw new CmsException(CmsProblemKind.Malformed, "SignerInfos fehlen.");

        var signers = new List<SignerInfo>();
        foreach (var sNode in signerInfosNode.Children())
            signers.Add(ParseSigner(sNode));

        return new CmsSignature(contentType, content, certs, signers);
    }

    public byte[] VerifySigner(SignerInfo signer, byte[]? detachedPayload, bool allowsSha1)
    {
        var payload = Content ?? detachedPayload
            ?? throw new CmsException(CmsProblemKind.Malformed, "Signierter Inhalt fehlt.");

        var signerCertDer = FindSignerCertificate(signer.SignerId)
            ?? throw new CmsException(CmsProblemKind.NoCertificate, "Signaturzertifikat fehlt.");

        var digestHashAlg = HashAlgorithmFromOid(signer.DigestAlgorithm, allowsSha1);
        byte[] dataToVerify;

        if (signer.SignedAttrsEncodedAsSet is not null)
        {
            // Verify contentType attribute matches encapContentInfo.eContentType
            if (!signer.SignedAttributes.TryGetValue(OidContentType, out var ctVal) ||
                ctVal.Tag != 0x06 || DerUtil.OidString(ctVal.Content) != ContentType)
                throw new CmsException(CmsProblemKind.Mismatch, "CMS contentType stimmt nicht überein.");

            // Verify messageDigest attribute matches hash(payload)
            if (!signer.SignedAttributes.TryGetValue(OidMessageDigest, out var mdVal) || mdVal.Tag != 0x04)
                throw new CmsException(CmsProblemKind.Mismatch, "CMS messageDigest fehlt.");

            var actualDigest = ComputeHash(digestHashAlg, payload);
            if (!actualDigest.AsSpan().SequenceEqual(mdVal.Content))
                throw new CmsException(CmsProblemKind.Mismatch, "CMS-Prüfsumme stimmt nicht überein.");

            // Verify ESS signingCertificate / signingCertificateV2 (RFC 5035)
            VerifyEssCertBinding(signer, signerCertDer);

            dataToVerify = signer.SignedAttrsEncodedAsSet;
        }
        else
        {
            dataToVerify = payload;
        }

        // Verify cryptographic signature using signer certificate public key
        using var cert = X509CertificateLoader.LoadCertificate(signerCertDer);
        VerifyCryptographicSignature(cert, signer.SignatureAlgorithm, signer.SignatureAlgorithmNode, digestHashAlg, dataToVerify, signer.Signature, allowsSha1);
        return signerCertDer;
    }

    public (bool Trusted, string? Problem, List<byte[]> ChainDer) EvaluateTrust(
        byte[] leafCertDer,
        DateTimeOffset? verifyTime,
        bool requireTimeStampingEku,
        IReadOnlyList<byte[]>? customAnchors = null)
    {
        using var leaf = X509CertificateLoader.LoadCertificate(leafCertDer);
        var intermediates = new List<X509Certificate2>();
        var customRoots = new List<X509Certificate2>();

        try
        {
            using var chain = new X509Chain();
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            chain.ChainPolicy.DisableCertificateDownloads = true;
            chain.ChainPolicy.VerificationTime = (verifyTime ?? DateTimeOffset.UtcNow).UtcDateTime;

            if (requireTimeStampingEku)
                chain.ChainPolicy.ApplicationPolicy.Add(new Oid(OidTimeStampingEku));

            foreach (var cDer in CertificatesDer)
            {
                if (!cDer.AsSpan().SequenceEqual(leafCertDer))
                {
                    var cert = X509CertificateLoader.LoadCertificate(cDer);
                    intermediates.Add(cert);
                    chain.ChainPolicy.ExtraStore.Add(cert);
                }
            }

            if (customAnchors is { Count: > 0 })
            {
                chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                foreach (var aDer in customAnchors)
                {
                    var root = X509CertificateLoader.LoadCertificate(aDer);
                    customRoots.Add(root);
                    chain.ChainPolicy.CustomTrustStore.Add(root);
                }
            }

            var ok = chain.Build(leaf);
            var chainBytes = new List<byte[]>();
            foreach (var el in chain.ChainElements)
                chainBytes.Add(el.Certificate.RawData);

            string? problem = null;
            if (!ok)
            {
                var reasons = chain.ChainStatus
                    .Select(s => s.StatusInformation?.Trim())
                    .Where(s => !string.IsNullOrEmpty(s))
                    .Distinct();
                problem = string.Join("; ", reasons);
                if (string.IsNullOrEmpty(problem))
                    problem = "Zertifikatskette nicht vertrauenswürdig.";
            }

            return (ok, problem, chainBytes);
        }
        finally
        {
            foreach (var c in intermediates) c.Dispose();
            foreach (var r in customRoots) r.Dispose();
        }
    }

    private static SignerInfo ParseSigner(DerNode sNode)
    {
        if (sNode.Tag != 0x30)
            throw new CmsException(CmsProblemKind.Malformed, "SignerInfo ist keine SEQUENCE.");

        var kids = sNode.Children();
        if (kids.Count < 5)
            throw new CmsException(CmsProblemKind.Malformed, "SignerInfo unvollständig.");

        var idx = 1; // skip version
        var sid = kids[idx++];
        var digestAlg = ReadAlgorithmOid(kids[idx++]);

        byte[]? signedAttrsSet = null;
        var attrs = new Dictionary<string, DerNode>(StringComparer.Ordinal);
        if (idx < kids.Count && kids[idx].Tag == 0xA0)
        {
            var saNode = kids[idx++];
            signedAttrsSet = DerUtil.Encode(0x31, saNode.Content);
            foreach (var attr in saNode.Children())
            {
                var parts = attr.Children();
                if (parts.Count < 2 || parts[0].Tag != 0x06 || parts[1].Tag != 0x31)
                    throw new CmsException(CmsProblemKind.Malformed, "Signiertes Attribut ungültig.");
                var oid = DerUtil.OidString(parts[0].Content);
                if (!attrs.TryAdd(oid, parts[1].Children().FirstOrDefault()
                    ?? throw new CmsException(CmsProblemKind.Malformed, "Attributwert fehlt.")))
                {
                    // RFC 5652 §5.3: duplicate signed attribute OIDs are forbidden
                    throw new CmsException(CmsProblemKind.Malformed, $"Doppeltes signiertes Attribut: {oid}");
                }
            }
        }

        if (idx + 2 > kids.Count)
            throw new CmsException(CmsProblemKind.Malformed, "Signatur in SignerInfo fehlt.");

        var sigAlgNode = kids[idx++];
        var sigAlg = ReadAlgorithmOid(sigAlgNode);
        var sigBytes = ReadOctetString(kids[idx]);

        return new SignerInfo(sid, digestAlg, signedAttrsSet, attrs, sigAlg, sigAlgNode, sigBytes);
    }

    private byte[]? FindSignerCertificate(DerNode sid)
    {
        foreach (var certDer in CertificatesDer)
        {
            try
            {
                var certNode = DerUtil.Parse(certDer);
                var tbs = certNode.Children()[0].Children();
                // TBSCertificate: optional [0] version, serialNumber, signature, issuer, ...
                var pos = tbs[0].Tag == 0xA0 ? 1 : 0;
                var serial = tbs[pos];
                var issuer = tbs[pos + 2];

                if (sid.Tag == 0x30) // IssuerAndSerialNumber
                {
                    var sidKids = sid.Children();
                    if (sidKids.Count == 2 &&
                        sidKids[0].Content.AsSpan().SequenceEqual(issuer.Content) &&
                        sidKids[1].Content.AsSpan().SequenceEqual(serial.Content))
                    {
                        return certDer;
                    }
                }
                else if (sid.Tag == 0x80) // SubjectKeyIdentifier
                {
                    using var x509 = X509CertificateLoader.LoadCertificate(certDer);
                    var ski = x509.Extensions.OfType<X509SubjectKeyIdentifierExtension>().FirstOrDefault();
                    if (ski is not null && ski.SubjectKeyIdentifierBytes.Span.SequenceEqual(sid.Content))
                        return certDer;
                }
            }
            catch
            {
                // skip malformed cert
            }
        }
        return null;
    }

    private static void VerifyEssCertBinding(SignerInfo signer, byte[] certDer)
    {
        if (signer.SignedAttributes.TryGetValue(OidSigningCertV2, out var v2))
        {
            var certsSeq = v2.Children().FirstOrDefault()?.Children();
            if (certsSeq is null || certsSeq.Count == 0)
                throw new CmsException(CmsProblemKind.Malformed, "ESS signingCertificateV2 leer.");

            var first = certsSeq[0].Children();
            if (first.Count == 0)
                throw new CmsException(CmsProblemKind.Malformed, "ESSCertIDv2 leer.");

            var hashAlg = HashAlgorithmName.SHA256;
            DerNode hashNode;
            if (first[0].Tag == 0x30) // optional hashAlgorithm AlgorithmIdentifier
            {
                hashAlg = HashAlgorithmFromOid(ReadAlgorithmOid(first[0]), allowsSha1: true);
                hashNode = first.Count > 1 ? first[1] : throw new CmsException(CmsProblemKind.Malformed, "ESSCertIDv2-Hash fehlt.");
            }
            else
            {
                hashNode = first[0];
            }

            if (hashNode.Tag != 0x04)
                throw new CmsException(CmsProblemKind.Malformed, "ESSCertIDv2-Hash ist kein OCTET STRING.");
            if (!ComputeHash(hashAlg, certDer).AsSpan().SequenceEqual(hashNode.Content))
                throw new CmsException(CmsProblemKind.Mismatch, "ESS signingCertificateV2 stimmt nicht mit dem Zertifikat überein.");
        }
        else if (signer.SignedAttributes.TryGetValue(OidSigningCert, out var v1))
        {
            var certsSeq = v1.Children().FirstOrDefault()?.Children();
            if (certsSeq is null || certsSeq.Count == 0)
                throw new CmsException(CmsProblemKind.Malformed, "ESS signingCertificate leer.");

            var hashNode = certsSeq[0].Children().FirstOrDefault();
            if (hashNode is null || hashNode.Tag != 0x04)
                throw new CmsException(CmsProblemKind.Malformed, "ESSCertID-Hash fehlt.");

            var actualSha1 = SHA1.HashData(certDer);
            if (!actualSha1.AsSpan().SequenceEqual(hashNode.Content))
                throw new CmsException(CmsProblemKind.Mismatch, "ESS signingCertificate stimmt nicht mit dem Zertifikat überein.");
        }
    }

    private static void VerifyCryptographicSignature(
        X509Certificate2 cert,
        string sigAlgOid,
        DerNode sigAlgNode,
        HashAlgorithmName digestAlg,
        byte[] data,
        byte[] signature,
        bool allowsSha1)
    {
        bool valid;
        switch (sigAlgOid)
        {
            // RSA PKCS#1 v1.5
            case "1.2.840.113549.1.1.1": // rsaEncryption (use digestAlg)
                valid = VerifyRsa(cert, data, signature, digestAlg, RSASignaturePadding.Pkcs1);
                break;
            case "1.2.840.113549.1.1.5": // sha1WithRSAEncryption
                if (!allowsSha1) throw new CmsException(CmsProblemKind.Unsupported, "SHA-1-Signatur wird abgelehnt.");
                valid = VerifyRsa(cert, data, signature, HashAlgorithmName.SHA1, RSASignaturePadding.Pkcs1);
                break;
            case "1.2.840.113549.1.1.11": // sha256WithRSAEncryption
                valid = VerifyRsa(cert, data, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                break;
            case "1.2.840.113549.1.1.12": // sha384WithRSAEncryption
                valid = VerifyRsa(cert, data, signature, HashAlgorithmName.SHA384, RSASignaturePadding.Pkcs1);
                break;
            case "1.2.840.113549.1.1.13": // sha512WithRSAEncryption
                valid = VerifyRsa(cert, data, signature, HashAlgorithmName.SHA512, RSASignaturePadding.Pkcs1);
                break;
            case "1.2.840.113549.1.1.10": // RSASSA-PSS
            {
                var pssHash = ParsePssHashAlg(sigAlgNode, allowsSha1) ?? digestAlg;
                valid = VerifyRsa(cert, data, signature, pssHash, RSASignaturePadding.Pss);
                break;
            }
            // ECDSA
            case "1.2.840.10045.2.1":
                valid = VerifyEcdsa(cert, data, signature, digestAlg);
                break;
            case "1.2.840.10045.4.1": // ecdsa-with-SHA1
                if (!allowsSha1) throw new CmsException(CmsProblemKind.Unsupported, "SHA-1-ECDSA wird abgelehnt.");
                valid = VerifyEcdsa(cert, data, signature, HashAlgorithmName.SHA1);
                break;
            case "1.2.840.10045.4.3.2": // ecdsa-with-SHA256
                valid = VerifyEcdsa(cert, data, signature, HashAlgorithmName.SHA256);
                break;
            case "1.2.840.10045.4.3.3": // ecdsa-with-SHA384
                valid = VerifyEcdsa(cert, data, signature, HashAlgorithmName.SHA384);
                break;
            case "1.2.840.10045.4.3.4": // ecdsa-with-SHA512
                valid = VerifyEcdsa(cert, data, signature, HashAlgorithmName.SHA512);
                break;
            default:
                throw new CmsException(CmsProblemKind.Unsupported, $"Unbekannter Signaturalgorithmus: {sigAlgOid}");
        }

        if (!valid)
            throw new CmsException(CmsProblemKind.Mismatch, "Kryptografische CMS-Signatur ist ungültig.");
    }

    private static bool VerifyRsa(X509Certificate2 cert, byte[] data, byte[] sig, HashAlgorithmName hash, RSASignaturePadding padding)
    {
        using var rsa = cert.GetRSAPublicKey()
            ?? throw new CmsException(CmsProblemKind.Unsupported, "Zertifikat enthält keinen RSA-Schlüssel.");
        return rsa.VerifyData(data, sig, hash, padding);
    }

    private static bool VerifyEcdsa(X509Certificate2 cert, byte[] data, byte[] sig, HashAlgorithmName hash)
    {
        using var ecdsa = cert.GetECDsaPublicKey()
            ?? throw new CmsException(CmsProblemKind.Unsupported, "Zertifikat enthält keinen ECDSA-Schlüssel.");
        return ecdsa.VerifyData(data, sig, hash, DSASignatureFormat.Rfc3279DerSequence);
    }

    private static HashAlgorithmName? ParsePssHashAlg(DerNode algNode, bool allowsSha1)
    {
        var kids = algNode.Children();
        if (kids.Count < 2 || kids[1].Tag != 0x30) return null;
        foreach (var param in kids[1].Children())
        {
            if (param.Tag == 0xA0) // hashAlgorithm [0]
            {
                var inner = param.Children().FirstOrDefault();
                if (inner is not null)
                    return HashAlgorithmFromOid(ReadAlgorithmOid(inner), allowsSha1);
            }
        }
        return null;
    }

    private static byte[] ReadOctetString(DerNode node)
    {
        if (node.Tag == 0x04)
            return node.Content;
        if (node.Tag == 0x24) // BER constructed octet string
        {
            var chunks = node.Children().Select(ReadOctetString).ToArray();
            return DerUtil.Concat(chunks);
        }
        throw new CmsException(CmsProblemKind.Malformed, "Erwarteter OCTET STRING fehlt.");
    }

    public static string ReadAlgorithmOid(DerNode seq)
    {
        if (seq.Tag != 0x30)
            throw new CmsException(CmsProblemKind.Malformed, "AlgorithmIdentifier ist keine SEQUENCE.");
        var kids = seq.Children();
        if (kids.Count == 0 || kids[0].Tag != 0x06)
            throw new CmsException(CmsProblemKind.Malformed, "AlgorithmIdentifier-OID fehlt.");
        return DerUtil.OidString(kids[0].Content);
    }

    public static HashAlgorithmName HashAlgorithmFromOid(string oid, bool allowsSha1) => oid switch
    {
        OidSha256 => HashAlgorithmName.SHA256,
        OidSha384 => HashAlgorithmName.SHA384,
        OidSha512 => HashAlgorithmName.SHA512,
        OidSha1 when allowsSha1 => HashAlgorithmName.SHA1,
        _ => throw new CmsException(CmsProblemKind.Unsupported, $"Hash-Algorithmus nicht unterstützt: {oid}")
    };

    public static byte[] ComputeHash(HashAlgorithmName alg, byte[] data)
    {
        if (alg == HashAlgorithmName.SHA256) return SHA256.HashData(data);
        if (alg == HashAlgorithmName.SHA384) return SHA384.HashData(data);
        if (alg == HashAlgorithmName.SHA512) return SHA512.HashData(data);
        if (alg == HashAlgorithmName.SHA1) return SHA1.HashData(data);
        throw new CmsException(CmsProblemKind.Unsupported, $"Unbekannter Hash-Algorithmus: {alg}");
    }
}
