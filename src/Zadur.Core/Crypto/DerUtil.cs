using System.Globalization;
using System.Numerics;
using System.Text;

namespace Zadur.Core.Crypto;

public sealed class DerException(string message) : Exception(message);

public sealed record DerNode(byte Tag, byte[] Content, byte[] Encoded)
{
    public List<DerNode> Children() => DerUtil.ParseAll(Content);
}

public static class DerUtil
{
    public static DerNode Parse(ReadOnlySpan<byte> data)
    {
        var (node, consumed) = ParseAt(data, 0);
        if (consumed != data.Length)
            throw new DerException("Unerwartete Bytes nach ASN.1-Struktur.");
        return node;
    }

    public static List<DerNode> ParseAll(ReadOnlySpan<byte> data)
    {
        var list = new List<DerNode>();
        var pos = 0;
        while (pos < data.Length)
        {
            var (node, next) = ParseAt(data, pos);
            list.Add(node);
            pos = next;
        }
        return list;
    }

    private static (DerNode Node, int NextOffset) ParseAt(ReadOnlySpan<byte> data, int offset)
    {
        if (offset >= data.Length)
            throw new DerException("ASN.1-Daten abgeschnitten.");

        var start = offset;
        var tag = data[offset++];
        if ((tag & 0x1F) == 0x1F)
            throw new DerException("Hohe ASN.1-Tag-Nummern werden nicht unterstützt.");

        if (offset >= data.Length)
            throw new DerException("ASN.1-Länge fehlt.");

        var firstLen = data[offset++];
        if (firstLen == 0x80)
        {
            // BER indefinite length (constructed only)
            if ((tag & 0x20) == 0)
                throw new DerException("Unbestimmte Länge nur für konstruierte Tags erlaubt.");
            var contentStart = offset;
            var pos = offset;
            while (true)
            {
                if (pos + 2 > data.Length)
                    throw new DerException("Fehlendes EOC-Ende bei unbestimmter BER-Länge.");
                if (data[pos] == 0x00 && data[pos + 1] == 0x00)
                {
                    var content = data[contentStart..pos].ToArray();
                    var next = pos + 2;
                    var encoded = data[start..next].ToArray();
                    return (new DerNode(tag, content, encoded), next);
                }
                (_, pos) = ParseAt(data, pos);
            }
        }

        int length;
        if ((firstLen & 0x80) == 0)
        {
            length = firstLen;
        }
        else
        {
            var count = firstLen & 0x7F;
            if (count == 0 || count > 4 || offset + count > data.Length)
                throw new DerException("Ungültige ASN.1-Längencodierung.");
            length = 0;
            for (var i = 0; i < count; i++)
                length = (length << 8) | data[offset++];
        }

        if (length < 0 || offset + length > data.Length)
            throw new DerException("ASN.1-Inhalt abgeschnitten.");

        var contentBytes = data.Slice(offset, length).ToArray();
        var end = offset + length;
        var encodedBytes = data[start..end].ToArray();
        return (new DerNode(tag, contentBytes, encodedBytes), end);
    }

    public static byte[] Encode(byte tag, ReadOnlySpan<byte> content)
    {
        var lenBytes = EncodeLength(content.Length);
        var result = new byte[1 + lenBytes.Length + content.Length];
        result[0] = tag;
        lenBytes.CopyTo(result, 1);
        content.CopyTo(result.AsSpan(1 + lenBytes.Length));
        return result;
    }

    public static byte[] Sequence(params byte[][] items) => Encode(0x30, Concat(items));
    public static byte[] Set(params byte[][] items) => Encode(0x31, Concat(items));
    public static byte[] OctetString(ReadOnlySpan<byte> bytes) => Encode(0x04, bytes);
    public static byte[] Boolean(bool value) => [0x01, 0x01, value ? (byte)0xFF : (byte)0x00];
    public static byte[] Null() => [0x05, 0x00];

    public static byte[] Integer(int value)
    {
        if (value == 0) return [0x02, 0x01, 0x00];
        var bytes = new BigInteger(value).ToByteArray(isUnsigned: false, isBigEndian: true);
        return Encode(0x02, bytes);
    }

    public static byte[] UnsignedInteger(ReadOnlySpan<byte> bigEndian)
    {
        var start = 0;
        while (start < bigEndian.Length - 1 && bigEndian[start] == 0)
            start++;
        var trimmed = bigEndian[start..];
        if (trimmed.Length == 0)
            return [0x02, 0x01, 0x00];
        if ((trimmed[0] & 0x80) != 0)
        {
            var prefixed = new byte[trimmed.Length + 1];
            trimmed.CopyTo(prefixed.AsSpan(1));
            return Encode(0x02, prefixed);
        }
        return Encode(0x02, trimmed);
    }

    public static byte[] Oid(string dotted)
    {
        var parts = dotted.Split('.').Select(ulong.Parse).ToArray();
        if (parts.Length < 2)
            throw new DerException($"Ungültige OID: {dotted}");

        var bytes = new List<byte> { (byte)(parts[0] * 40 + parts[1]) };
        for (var i = 2; i < parts.Length; i++)
        {
            var val = parts[i];
            var stack = new Stack<byte>();
            stack.Push((byte)(val & 0x7F));
            val >>= 7;
            while (val > 0)
            {
                stack.Push((byte)((val & 0x7F) | 0x80));
                val >>= 7;
            }
            while (stack.Count > 0) bytes.Add(stack.Pop());
        }
        return Encode(0x06, bytes.ToArray());
    }

    public static string OidString(ReadOnlySpan<byte> content)
    {
        if (content.Length == 0)
            throw new DerException("Leere OID.");

        var first = content[0];
        var a = Math.Min(first / 40, 2);
        var b = first - a * 40;
        var sb = new StringBuilder();
        sb.Append(a).Append('.').Append(b);

        ulong current = 0;
        for (var i = 1; i < content.Length; i++)
        {
            var byt = content[i];
            current = (current << 7) | (uint)(byt & 0x7F);
            if ((byt & 0x80) == 0)
            {
                sb.Append('.').Append(current);
                current = 0;
            }
        }
        return sb.ToString();
    }

    public static int IntegerValue(DerNode node)
    {
        if (node.Tag != 0x02 || node.Content.Length == 0 || node.Content.Length > 4)
            throw new DerException("Ungültige ASN.1-Ganzzahl.");
        var big = new BigInteger(node.Content, isUnsigned: false, isBigEndian: true);
        return (int)big;
    }

    public static DateTimeOffset GeneralizedTime(DerNode node)
    {
        if (node.Tag != 0x18)
            throw new DerException("Erwartete ASN.1 GeneralizedTime.");

        var s = Encoding.ASCII.GetString(node.Content);
        if (!s.EndsWith('Z') || s.Length < 15)
            throw new DerException($"Ungültige GeneralizedTime: {s}");

        var core = s[..^1];
        string[] formats =
        [
            "yyyyMMddHHmmss",
            "yyyyMMddHHmmss.f",
            "yyyyMMddHHmmss.ff",
            "yyyyMMddHHmmss.fff",
            "yyyyMMddHHmmss.ffff",
            "yyyyMMddHHmmss.fffff",
            "yyyyMMddHHmmss.ffffff",
            "yyyyMMddHHmmss.fffffff",
        ];
        if (DateTimeOffset.TryParseExact(core + "Z", formats.Select(f => f + "'Z'").ToArray(),
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dt))
            return dt;

        // Fallback for >7 fractional digits: truncate to 7
        var dot = core.IndexOf('.');
        if (dot == 14 && core.Length > 22)
        {
            var truncated = core[..22] + "Z";
            if (DateTimeOffset.TryParseExact(truncated, "yyyyMMddHHmmss.fffffff'Z'",
                    CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt))
                return dt;
        }

        throw new DerException($"Unlesbare GeneralizedTime: {s}");
    }

    public static byte[] Concat(params byte[][] parts)
    {
        var total = parts.Sum(p => p.Length);
        var buf = new byte[total];
        var pos = 0;
        foreach (var p in parts)
        {
            p.CopyTo(buf, pos);
            pos += p.Length;
        }
        return buf;
    }

    private static byte[] EncodeLength(int length)
    {
        if (length < 0x80)
            return [(byte)length];
        if (length <= 0xFF)
            return [0x81, (byte)length];
        if (length <= 0xFFFF)
            return [0x82, (byte)(length >> 8), (byte)(length & 0xFF)];
        if (length <= 0xFFFFFF)
            return [0x83, (byte)(length >> 16), (byte)((length >> 8) & 0xFF), (byte)(length & 0xFF)];
        return [0x84, (byte)(length >> 24), (byte)((length >> 16) & 0xFF), (byte)((length >> 8) & 0xFF), (byte)(length & 0xFF)];
    }
}
