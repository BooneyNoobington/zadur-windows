using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Zadur.Core.Crypto;

public sealed record SshPublicKey(string Type, byte[] Blob, string Comment)
{
    public string Key => $"{Type} {Convert.ToBase64String(Blob)}";
    public string Line => string.IsNullOrEmpty(Comment) ? Key : $"{Key} {Comment}";

    public string Fingerprint
    {
        get
        {
            var digest = SHA256.HashData(Blob);
            return "SHA256:" + Convert.ToBase64String(digest).TrimEnd('=');
        }
    }

    public bool Equals(SshPublicKey? other) =>
        other is not null && Type == other.Type && Blob.AsSpan().SequenceEqual(other.Blob) && Comment == other.Comment;

    public override int GetHashCode() => HashCode.Combine(Type, Fingerprint);

    public static SshPublicKey? Parse(string line)
    {
        var parts = line.Trim().Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return null;
        try
        {
            var blob = Convert.FromBase64String(parts[1]);
            var reader = new SshReader(blob);
            var blobType = reader.ReadString();
            if (blobType != parts[0]) return null;
            return new SshPublicKey(parts[0], blob, parts.Length > 2 ? parts[2].Trim() : string.Empty);
        }
        catch
        {
            return null;
        }
    }

    public static SshPublicKey FromEd25519(byte[] rawPubKey32, string comment = "")
    {
        var blob = SshWriter.Concat(SshWriter.String("ssh-ed25519"), SshWriter.Bytes(rawPubKey32));
        return new SshPublicKey("ssh-ed25519", blob, comment);
    }

    internal bool? Verify(byte[] signatureBlob, byte[] signedBytes)
    {
        try
        {
            var sigReader = new SshReader(signatureBlob);
            var sigAlg = sigReader.ReadString();
            var rawSig = sigReader.ReadBytes();
            if (!sigReader.AtEnd) return false;

            var keyReader = new SshReader(Blob);
            var keyType = keyReader.ReadString();

            switch (keyType)
            {
                case "ssh-ed25519":
                {
                    if (sigAlg != "ssh-ed25519") return false;
                    var rawPub = keyReader.ReadBytes();
                    return Ed25519.Verify(rawPub, signedBytes, rawSig);
                }

                case "ecdsa-sha2-nistp256":
                case "ecdsa-sha2-nistp384":
                case "ecdsa-sha2-nistp521":
                {
                    if (sigAlg != keyType) return false;
                    _ = keyReader.ReadString(); // curve name
                    var q = keyReader.ReadBytes();
                    var (curve, coordLen, hashAlg) = keyType switch
                    {
                        "ecdsa-sha2-nistp256" => (ECCurve.NamedCurves.nistP256, 32, HashAlgorithmName.SHA256),
                        "ecdsa-sha2-nistp384" => (ECCurve.NamedCurves.nistP384, 48, HashAlgorithmName.SHA384),
                        _ => (ECCurve.NamedCurves.nistP521, 66, HashAlgorithmName.SHA512)
                    };
                    if (q.Length != 1 + 2 * coordLen || q[0] != 0x04) return false;
                    var ecParams = new ECParameters
                    {
                        Curve = curve,
                        Q = new ECPoint
                        {
                            X = q[1..(1 + coordLen)],
                            Y = q[(1 + coordLen)..]
                        }
                    };
                    var rs = new SshReader(rawSig);
                    var r = PadUnsignedMpint(rs.ReadBytes(), coordLen);
                    var s = PadUnsignedMpint(rs.ReadBytes(), coordLen);
                    if (r is null || s is null) return false;
                    var ieeeSig = new byte[2 * coordLen];
                    r.CopyTo(ieeeSig, 0);
                    s.CopyTo(ieeeSig, coordLen);

                    using var ecdsa = ECDsa.Create(ecParams);
                    return ecdsa.VerifyData(signedBytes, ieeeSig, hashAlg, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
                }

                case "ssh-rsa":
                {
                    // Reject SHA-1 ssh-rsa signatures
                    HashAlgorithmName hashAlg;
                    if (sigAlg == "rsa-sha2-512") hashAlg = HashAlgorithmName.SHA512;
                    else if (sigAlg == "rsa-sha2-256") hashAlg = HashAlgorithmName.SHA256;
                    else return false;

                    var e = StripLeadingZeros(keyReader.ReadBytes());
                    var n = StripLeadingZeros(keyReader.ReadBytes());
                    using var rsa = RSA.Create();
                    rsa.ImportParameters(new RSAParameters { Exponent = e, Modulus = n });
                    return rsa.VerifyData(signedBytes, rawSig, hashAlg, RSASignaturePadding.Pkcs1);
                }

                default:
                    return null; // Unsupported (e.g., FIDO sk-ssh-*) -> cannotCheck
            }
        }
        catch
        {
            return false;
        }
    }

    private static byte[] StripLeadingZeros(byte[] bytes)
    {
        var i = 0;
        while (i < bytes.Length - 1 && bytes[i] == 0) i++;
        return bytes[i..];
    }

    private static byte[]? PadUnsignedMpint(byte[] bytes, int targetLen)
    {
        var trimmed = StripLeadingZeros(bytes);
        if (trimmed.Length > targetLen) return null;
        var outBuf = new byte[targetLen];
        Buffer.BlockCopy(trimmed, 0, outBuf, targetLen - trimmed.Length, trimmed.Length);
        return outBuf;
    }
}

public sealed class SshSignature
{
    public const string GitNamespace = "git";
    private const string Magic = "SSHSIG";
    private const string BeginMarker = "-----BEGIN SSH SIGNATURE-----";
    private const string EndMarker = "-----END SSH SIGNATURE-----";

    public SshPublicKey Key { get; }
    public string Namespace { get; }
    private readonly string _hashAlgorithm;
    private readonly byte[] _signatureBlob;

    private SshSignature(SshPublicKey key, string ns, string hashAlg, byte[] sigBlob)
    {
        Key = key;
        Namespace = ns;
        _hashAlgorithm = hashAlg;
        _signatureBlob = sigBlob;
    }

    public static SshSignature? Parse(string armored)
    {
        var start = armored.IndexOf(BeginMarker, StringComparison.Ordinal);
        var end = armored.IndexOf(EndMarker, StringComparison.Ordinal);
        if (start < 0 || end <= start) return null;

        var b64 = string.Concat(
            armored[(start + BeginMarker.Length)..end]
                .Split(['\r', '\n', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries));
        try
        {
            var raw = Convert.FromBase64String(b64);
            var reader = new SshReader(raw);
            var magic = reader.ReadRaw(6);
            if (Encoding.ASCII.GetString(magic) != Magic) return null;
            var version = reader.ReadUInt32();
            if (version != 1) return null;

            var pubBlob = reader.ReadBytes();
            var ns = reader.ReadString();
            var reserved = reader.ReadBytes();
            if (reserved.Length != 0) return null;
            var hashAlg = reader.ReadString();
            var sigBlob = reader.ReadBytes();
            if (!reader.AtEnd) return null;

            var keyReader = new SshReader(pubBlob);
            var keyType = keyReader.ReadString();
            var key = new SshPublicKey(keyType, pubBlob, string.Empty);
            return new SshSignature(key, ns, hashAlg, sigBlob);
        }
        catch
        {
            return null;
        }
    }

    public bool? Verify(byte[] data, string expectedNamespace = GitNamespace)
    {
        if (Namespace != expectedNamespace)
            return false;

        byte[] digest;
        if (_hashAlgorithm == "sha512") digest = SHA512.HashData(data);
        else if (_hashAlgorithm == "sha256") digest = SHA256.HashData(data);
        else return false;

        var signedBytes = BuildSignedBytes(Namespace, _hashAlgorithm, digest);
        return Key.Verify(_signatureBlob, signedBytes);
    }

    public static string SignEd25519(byte[] seed32, byte[] data, string ns = GitNamespace)
    {
        var pub32 = Ed25519.PublicKeyFromSeed(seed32);
        var pubKey = SshPublicKey.FromEd25519(pub32);
        var digest = SHA512.HashData(data);
        var signedBytes = BuildSignedBytes(ns, "sha512", digest);
        var rawSig = Ed25519.Sign(seed32, signedBytes);
        var sigBlob = SshWriter.Concat(SshWriter.String("ssh-ed25519"), SshWriter.Bytes(rawSig));

        var payload = SshWriter.Concat(
            Encoding.ASCII.GetBytes(Magic),
            SshWriter.UInt32(1),
            SshWriter.Bytes(pubKey.Blob),
            SshWriter.String(ns),
            SshWriter.Bytes([]),
            SshWriter.String("sha512"),
            SshWriter.Bytes(sigBlob));

        var b64 = Convert.ToBase64String(payload);
        var sb = new StringBuilder();
        sb.Append(BeginMarker).Append('\n');
        for (var i = 0; i < b64.Length; i += 70)
            sb.Append(b64, i, Math.Min(70, b64.Length - i)).Append('\n');
        sb.Append(EndMarker).Append('\n');
        return sb.ToString();
    }

    private static byte[] BuildSignedBytes(string ns, string hashAlg, byte[] digest) =>
        SshWriter.Concat(
            Encoding.ASCII.GetBytes(Magic),
            SshWriter.String(ns),
            SshWriter.Bytes([]),
            SshWriter.String(hashAlg),
            SshWriter.Bytes(digest));
}

internal ref struct SshReader(ReadOnlySpan<byte> data)
{
    private readonly ReadOnlySpan<byte> _data = data;
    private int _pos = 0;

    public bool AtEnd => _pos == _data.Length;

    public byte[] ReadRaw(int len)
    {
        if (_pos + len > _data.Length) throw new FormatException("SSH-Daten abgeschnitten.");
        var slice = _data.Slice(_pos, len).ToArray();
        _pos += len;
        return slice;
    }

    public uint ReadUInt32()
    {
        if (_pos + 4 > _data.Length) throw new FormatException("SSH-UInt32 abgeschnitten.");
        var val = BinaryPrimitives.ReadUInt32BigEndian(_data.Slice(_pos, 4));
        _pos += 4;
        return val;
    }

    public byte[] ReadBytes()
    {
        var len = ReadUInt32();
        if (len > 16 * 1024 * 1024 || _pos + (int)len > _data.Length)
            throw new FormatException("SSH-Bytefeld abgeschnitten.");
        var slice = _data.Slice(_pos, (int)len).ToArray();
        _pos += (int)len;
        return slice;
    }

    public string ReadString() => Encoding.UTF8.GetString(ReadBytes());
}

internal static class SshWriter
{
    public static byte[] UInt32(uint value)
    {
        var b = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(b, value);
        return b;
    }

    public static byte[] Bytes(ReadOnlySpan<byte> bytes)
    {
        var buf = new byte[4 + bytes.Length];
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(0, 4), (uint)bytes.Length);
        bytes.CopyTo(buf.AsSpan(4));
        return buf;
    }

    public static byte[] String(string text) => Bytes(Encoding.UTF8.GetBytes(text));

    public static byte[] Concat(params byte[][] parts) => DerUtil.Concat(parts);
}
