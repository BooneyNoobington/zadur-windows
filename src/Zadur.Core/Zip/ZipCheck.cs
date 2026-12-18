using System.Buffers.Binary;
using System.Text;

namespace Zadur.Core.Zip;

public sealed class ZipCheckException(string message) : Exception(message);

public sealed record ZipEntryInfo(
    string Name,
    byte[] NameBytes,
    uint? UnixMode,
    bool Encrypted,
    ushort Method,
    uint Checksum,
    ulong CompressedSize,
    ulong UncompressedSize,
    ulong LocalHeaderOffset);

public static class ZipCheck
{
    private const uint EocdSig = 0x06054B50;
    private const uint Zip64LocatorSig = 0x07064B50;
    private const uint Zip64EocdSig = 0x06064B50;
    private const uint CentralDirSig = 0x02014B50;
    private const uint LocalFileSig = 0x04034B50;

    public static void Check(string zipPath)
    {
        var entries = ReadEntries(zipPath);
        var fileLen = (ulong)new FileInfo(zipPath).Length;
        ulong totalCompressed = 0;

        foreach (var entry in entries)
        {
            if (entry.Encrypted)
                throw new ZipCheckException($"Das Archiv „{Path.GetFileName(zipPath)}“ ist verschlüsselt und wird nicht ausgepackt.");

            ValidateEntryName(zipPath, entry.Name, entry.NameBytes);

            if (entry.UnixMode is not null)
            {
                var fileType = entry.UnixMode.Value & 0xF000; // octal 0170000
                // Allow only: unspecified (0), regular file (0100000 = 0x8000), directory (0040000 = 0x4000)
                if (fileType is not (0 or 0x8000 or 0x4000))
                    throw new ZipCheckException($"Unsicherer Eintrag (Verknüpfung/Gerät) im Archiv: „{entry.Name}“.");
            }

            if (entry.CompressedSize > fileLen || totalCompressed > fileLen - entry.CompressedSize)
                throw new ZipCheckException($"Das Archiv „{Path.GetFileName(zipPath)}“ enthält überlappende oder beschädigte Einträge.");
            totalCompressed += entry.CompressedSize;
        }
    }

    public static List<ZipEntryInfo> ReadEntries(string zipPath)
    {
        using var fs = File.OpenRead(zipPath);
        if (fs.Length < 22)
            throw new ZipCheckException($"„{Path.GetFileName(zipPath)}“ ist kein ZIP-Archiv.");

        var tailLen = (int)Math.Min(fs.Length, 22 + 65535);
        var tailStart = fs.Length - tailLen;
        var tail = new byte[tailLen];
        fs.Position = tailStart;
        fs.ReadExactly(tail);

        var eocdPos = -1;
        for (var i = tailLen - 22; i >= 0; i--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i, 4)) == EocdSig)
            {
                var commentLen = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(i + 20, 2));
                if (i + 22 + commentLen == tailLen)
                {
                    eocdPos = i;
                    break;
                }
            }
        }

        if (eocdPos < 0)
            throw new ZipCheckException($"„{Path.GetFileName(zipPath)}“ ist kein gültiges ZIP-Archiv.");

        ulong entryCount = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(eocdPos + 10, 2));
        ulong cdSize = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(eocdPos + 12, 4));
        ulong cdOffset = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(eocdPos + 16, 4));

        // Check ZIP64 EOCD Locator immediately before EOCD
        var absEocd = tailStart + eocdPos;
        if (entryCount == 0xFFFF || cdSize == 0xFFFFFFFF || cdOffset == 0xFFFFFFFF)
        {
            if (absEocd < 20)
                throw new ZipCheckException($"Beschädigter ZIP64-Header in „{Path.GetFileName(zipPath)}“.");

            var locator = new byte[20];
            fs.Position = absEocd - 20;
            fs.ReadExactly(locator);
            if (BinaryPrimitives.ReadUInt32LittleEndian(locator.AsSpan(0, 4)) != Zip64LocatorSig)
                throw new ZipCheckException($"Fehlender ZIP64-Locator in „{Path.GetFileName(zipPath)}“.");

            var zip64EocdOffset = (long)BinaryPrimitives.ReadUInt64LittleEndian(locator.AsSpan(8, 8));
            if (zip64EocdOffset < 0 || zip64EocdOffset + 56 > fs.Length)
                throw new ZipCheckException($"Ungültiger ZIP64-Offset in „{Path.GetFileName(zipPath)}“.");

            var z64 = new byte[56];
            fs.Position = zip64EocdOffset;
            fs.ReadExactly(z64);
            if (BinaryPrimitives.ReadUInt32LittleEndian(z64.AsSpan(0, 4)) != Zip64EocdSig)
                throw new ZipCheckException($"Ungültiger ZIP64-EOCD in „{Path.GetFileName(zipPath)}“.");

            entryCount = BinaryPrimitives.ReadUInt64LittleEndian(z64.AsSpan(32, 8));
            cdSize = BinaryPrimitives.ReadUInt64LittleEndian(z64.AsSpan(40, 8));
            cdOffset = BinaryPrimitives.ReadUInt64LittleEndian(z64.AsSpan(48, 8));
        }

        if (cdOffset > (ulong)fs.Length || cdSize > (ulong)fs.Length - cdOffset || cdSize > 256UL * 1024 * 1024)
            throw new ZipCheckException($"Beschädigtes Inhaltsverzeichnis in „{Path.GetFileName(zipPath)}“.");

        var cd = new byte[(int)cdSize];
        fs.Position = (long)cdOffset;
        fs.ReadExactly(cd);

        var entries = new List<ZipEntryInfo>((int)Math.Min(entryCount, 65536));
        var pos = 0;
        for (ulong i = 0; i < entryCount; i++)
        {
            if (pos + 46 > cd.Length || BinaryPrimitives.ReadUInt32LittleEndian(cd.AsSpan(pos, 4)) != CentralDirSig)
                throw new ZipCheckException($"Beschädigter Zentralverzeichnis-Eintrag in „{Path.GetFileName(zipPath)}“.");

            var madeBy = BinaryPrimitives.ReadUInt16LittleEndian(cd.AsSpan(pos + 4, 2));
            var flags = BinaryPrimitives.ReadUInt16LittleEndian(cd.AsSpan(pos + 8, 2));
            var method = BinaryPrimitives.ReadUInt16LittleEndian(cd.AsSpan(pos + 10, 2));
            var crc = BinaryPrimitives.ReadUInt32LittleEndian(cd.AsSpan(pos + 16, 4));
            ulong compSize = BinaryPrimitives.ReadUInt32LittleEndian(cd.AsSpan(pos + 20, 4));
            ulong uncompSize = BinaryPrimitives.ReadUInt32LittleEndian(cd.AsSpan(pos + 24, 4));
            var nameLen = BinaryPrimitives.ReadUInt16LittleEndian(cd.AsSpan(pos + 28, 2));
            var extraLen = BinaryPrimitives.ReadUInt16LittleEndian(cd.AsSpan(pos + 30, 2));
            var commentLen = BinaryPrimitives.ReadUInt16LittleEndian(cd.AsSpan(pos + 32, 2));
            var extAttr = BinaryPrimitives.ReadUInt32LittleEndian(cd.AsSpan(pos + 38, 4));
            ulong localOffset = BinaryPrimitives.ReadUInt32LittleEndian(cd.AsSpan(pos + 42, 4));

            var totalRec = 46 + nameLen + extraLen + commentLen;
            if (pos + totalRec > cd.Length)
                throw new ZipCheckException($"Abgeschnittener Eintrag im Archiv „{Path.GetFileName(zipPath)}“.");

            var nameBytes = cd.AsSpan(pos + 46, nameLen).ToArray();
            var name = Encoding.UTF8.GetString(nameBytes);

            if (uncompSize == 0xFFFFFFFF || compSize == 0xFFFFFFFF || localOffset == 0xFFFFFFFF)
            {
                ParseZip64Extra(cd.AsSpan(pos + 46 + nameLen, extraLen), ref uncompSize, ref compSize, ref localOffset);
            }

            var hostOs = madeBy >> 8;
            uint? unixMode = hostOs is 3 or 19 ? (extAttr >> 16) : null;

            entries.Add(new ZipEntryInfo(
                name,
                nameBytes,
                unixMode,
                Encrypted: (flags & 1) != 0,
                Method: method,
                Checksum: crc,
                CompressedSize: compSize,
                UncompressedSize: uncompSize,
                LocalHeaderOffset: localOffset));

            pos += totalRec;
        }

        return entries;
    }

    /// <summary>
    /// Peeks the very first 30-byte Local File Header to read the top-level folder name without opening the whole archive.
    /// </summary>
    public static string? PeekRootFolderName(string zipPath)
    {
        try
        {
            using var fs = File.OpenRead(zipPath);
            var header = new byte[30];
            if (fs.Read(header, 0, 30) < 30) return null;
            if (BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0, 4)) != LocalFileSig) return null;
            var nameLen = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(26, 2));
            if (nameLen == 0 || nameLen > 4096) return null;
            var nameBytes = new byte[nameLen];
            if (fs.Read(nameBytes, 0, nameLen) < nameLen) return null;
            var name = Encoding.UTF8.GetString(nameBytes);
            var slash = name.IndexOf('/');
            return slash > 0 ? name[..slash] : name;
        }
        catch
        {
            return null;
        }
    }

    private static void ValidateEntryName(string zipPath, string name, byte[] rawBytes)
    {
        if (string.IsNullOrEmpty(name))
            throw new ZipCheckException($"Leerer Dateiname im Archiv „{Path.GetFileName(zipPath)}“.");
        if (Array.IndexOf(rawBytes, (byte)0) >= 0)
            throw new ZipCheckException($"Ungültiges Nullzeichen im Archiv „{Path.GetFileName(zipPath)}“.");
        if (name.StartsWith('/') || name.Contains('\\'))
            throw new ZipCheckException($"Unsicherer Pfad im Archiv: „{name}“.");
        foreach (var part in name.Split('/'))
        {
            if (part == "..")
                throw new ZipCheckException($"Pfadausbruch im Archiv: „{name}“.");
        }
        // Guard against Windows drive letters in ZIP entry names (e.g. "C:foo")
        if (name.Length >= 2 && char.IsLetter(name[0]) && name[1] == ':')
            throw new ZipCheckException($"Unsicherer Laufwerkspfad im Archiv: „{name}“.");
    }

    private static void ParseZip64Extra(ReadOnlySpan<byte> extra, ref ulong uncomp, ref ulong comp, ref ulong offset)
    {
        var p = 0;
        while (p + 4 <= extra.Length)
        {
            var id = BinaryPrimitives.ReadUInt16LittleEndian(extra[p..]);
            var len = BinaryPrimitives.ReadUInt16LittleEndian(extra[(p + 2)..]);
            p += 4;
            if (p + len > extra.Length) break;
            if (id == 0x0001)
            {
                var fp = p;
                if (uncomp == 0xFFFFFFFF && fp + 8 <= p + len)
                {
                    uncomp = BinaryPrimitives.ReadUInt64LittleEndian(extra[fp..]);
                    fp += 8;
                }
                if (comp == 0xFFFFFFFF && fp + 8 <= p + len)
                {
                    comp = BinaryPrimitives.ReadUInt64LittleEndian(extra[fp..]);
                    fp += 8;
                }
                if (offset == 0xFFFFFFFF && fp + 8 <= p + len)
                {
                    offset = BinaryPrimitives.ReadUInt64LittleEndian(extra[fp..]);
                }
                break;
            }
            p += len;
        }
    }
}
