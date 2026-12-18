using System.Numerics;
using System.Security.Cryptography;

namespace Zadur.Core.Crypto;

/// <summary>
/// Pure-C# RFC 8032 Ed25519 signing and verification using BigInteger + SHA-512.
/// Zero native or external dependencies; deterministic and exact against RFC 8032 vectors.
/// </summary>
public static class Ed25519
{
    private static readonly BigInteger P = (BigInteger.One << 255) - 19;
    private static readonly BigInteger L = (BigInteger.One << 252) + BigInteger.Parse("27742317777372353535851937790883648493");
    private static readonly BigInteger D = Mod(-121665 * ModInv(121666));
    private static readonly BigInteger SqrtM1 = BigInteger.ModPow(2, (P - 1) / 4, P);
    private static readonly ExtendedPoint BasePoint;

    static Ed25519()
    {
        var by = Mod(4 * ModInv(5));
        var bx = RecoverX(by, 0)!.Value;
        BasePoint = new ExtendedPoint(bx, by, BigInteger.One, Mod(bx * by));
    }

    public static byte[] PublicKeyFromSeed(ReadOnlySpan<byte> seed32)
    {
        if (seed32.Length != 32)
            throw new ArgumentException("Ed25519-Seed muss 32 Bytes lang sein.", nameof(seed32));

        var h = SHA512.HashData(seed32);
        var a = ClampScalar(h.AsSpan(0, 32));
        return EncodePoint(ScalarMul(BasePoint, a));
    }

    public static byte[] Sign(ReadOnlySpan<byte> seed32, ReadOnlySpan<byte> message)
    {
        if (seed32.Length != 32)
            throw new ArgumentException("Ed25519-Seed muss 32 Bytes lang sein.", nameof(seed32));

        var h = SHA512.HashData(seed32);
        var a = ClampScalar(h.AsSpan(0, 32));
        var prefix = h.AsSpan(32, 32);
        var pub = EncodePoint(ScalarMul(BasePoint, a));

        var rHash = HashConcat(prefix, message);
        var r = ModL(FromLittleEndian(rHash));
        var rPoint = EncodePoint(ScalarMul(BasePoint, r));

        var kHash = HashConcat(rPoint, pub, message);
        var k = ModL(FromLittleEndian(kHash));
        var s = ModL(r + k * a);

        var sig = new byte[64];
        rPoint.CopyTo(sig, 0);
        ToLittleEndian32(s).CopyTo(sig, 32);
        return sig;
    }

    public static bool Verify(ReadOnlySpan<byte> publicKey32, ReadOnlySpan<byte> message, ReadOnlySpan<byte> signature64)
    {
        if (publicKey32.Length != 32 || signature64.Length != 64)
            return false;

        var aPoint = DecodePoint(publicKey32);
        if (aPoint is null) return false;

        var rBytes = signature64[..32];
        var sBytes = signature64[32..];
        var rPoint = DecodePoint(rBytes);
        if (rPoint is null) return false;

        var s = FromLittleEndian(sBytes);
        if (s >= L) return false;

        var kHash = HashConcat(rBytes, publicKey32, message);
        var k = ModL(FromLittleEndian(kHash));

        // Check [s]B == R + [k]A (RFC 8032 §5.1.7)
        var lhs = ScalarMul(BasePoint, s);
        var rhs = PointAdd(rPoint.Value, ScalarMul(aPoint.Value, k));
        return PointsEqual(lhs, rhs);
    }

    private readonly record struct ExtendedPoint(BigInteger X, BigInteger Y, BigInteger Z, BigInteger T);

    private static ExtendedPoint Identity => new(BigInteger.Zero, BigInteger.One, BigInteger.One, BigInteger.Zero);

    private static ExtendedPoint PointAdd(ExtendedPoint p1, ExtendedPoint p2)
    {
        var a = Mod((p1.Y - p1.X) * (p2.Y - p2.X));
        var b = Mod((p1.Y + p1.X) * (p2.Y + p2.X));
        var c = Mod(2 * p1.T * p2.T * D);
        var d = Mod(2 * p1.Z * p2.Z);
        var e = Mod(b - a);
        var f = Mod(d - c);
        var g = Mod(d + c);
        var h = Mod(b + a);
        return new ExtendedPoint(Mod(e * f), Mod(g * h), Mod(f * g), Mod(e * h));
    }

    private static ExtendedPoint ScalarMul(ExtendedPoint pt, BigInteger scalar)
    {
        var q = Identity;
        var addend = pt;
        var n = scalar;
        while (n > 0)
        {
            if (!n.IsEven)
                q = PointAdd(q, addend);
            addend = PointAdd(addend, addend);
            n >>= 1;
        }
        return q;
    }

    private static bool PointsEqual(ExtendedPoint p1, ExtendedPoint p2) =>
        Mod(p1.X * p2.Z - p2.X * p1.Z) == 0 &&
        Mod(p1.Y * p2.Z - p2.Y * p1.Z) == 0;

    private static byte[] EncodePoint(ExtendedPoint pt)
    {
        var zInv = ModInv(pt.Z);
        var x = Mod(pt.X * zInv);
        var y = Mod(pt.Y * zInv);
        var bytes = ToLittleEndian32(y);
        if (!x.IsEven)
            bytes[31] |= 0x80;
        return bytes;
    }

    private static ExtendedPoint? DecodePoint(ReadOnlySpan<byte> bytes32)
    {
        if (bytes32.Length != 32) return null;
        var copy = bytes32.ToArray();
        var sign = (copy[31] >> 7) & 1;
        copy[31] &= 0x7F;
        var y = FromLittleEndian(copy);
        if (y >= P) return null;

        var x = RecoverX(y, sign);
        if (x is null) return null;
        return new ExtendedPoint(x.Value, y, BigInteger.One, Mod(x.Value * y));
    }

    private static BigInteger? RecoverX(BigInteger y, int sign)
    {
        var y2 = Mod(y * y);
        var u = Mod(y2 - 1);
        var v = Mod(D * y2 + 1);
        var v3 = Mod(v * v * v);
        var v7 = Mod(v3 * v3 * v);
        var x = Mod(u * v3 * BigInteger.ModPow(Mod(u * v7), (P - 5) / 8, P));

        var vx2 = Mod(v * x * x);
        if (vx2 != u)
        {
            if (vx2 != Mod(-u))
                return null;
            x = Mod(x * SqrtM1);
        }

        if (x == 0 && sign == 1)
            return null;
        if ((x.IsEven ? 0 : 1) != sign)
            x = Mod(P - x);
        return x;
    }

    private static BigInteger ClampScalar(ReadOnlySpan<byte> h0)
    {
        var a = h0.ToArray();
        a[0] &= 248;
        a[31] &= 127;
        a[31] |= 64;
        return FromLittleEndian(a);
    }

    private static BigInteger Mod(BigInteger x)
    {
        var r = x % P;
        return r < 0 ? r + P : r;
    }

    private static BigInteger ModL(BigInteger x)
    {
        var r = x % L;
        return r < 0 ? r + L : r;
    }

    private static BigInteger ModInv(BigInteger x) => BigInteger.ModPow(Mod(x), P - 2, P);

    private static BigInteger FromLittleEndian(ReadOnlySpan<byte> bytes) =>
        new(bytes, isUnsigned: true, isBigEndian: false);

    private static byte[] ToLittleEndian32(BigInteger value)
    {
        var raw = value.ToByteArray(isUnsigned: true, isBigEndian: false);
        var result = new byte[32];
        Buffer.BlockCopy(raw, 0, result, 0, Math.Min(raw.Length, 32));
        return result;
    }

    private static byte[] HashConcat(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        using var inc = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        inc.AppendData(a);
        inc.AppendData(b);
        return inc.GetCurrentHash();
    }

    private static byte[] HashConcat(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b, ReadOnlySpan<byte> c)
    {
        using var inc = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        inc.AppendData(a);
        inc.AppendData(b);
        inc.AppendData(c);
        return inc.GetCurrentHash();
    }
}
