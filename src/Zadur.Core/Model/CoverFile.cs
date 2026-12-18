using System.Buffers.Binary;

namespace Zadur.Core.Model;

public sealed class CoverException(string message) : Exception(message);

public interface ICoverImageProcessor
{
    (int Width, int Height)? GetPixelSize(byte[] data);
    byte[] ConvertToUprightJpeg(byte[] data, int maxPixels, int quality = 90);
}

public static class CoverFile
{
    public const int MaxPixels = 4000;
    private static readonly HashSet<string> NativeFormats = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png" };

    /// <summary>
    /// Optional platform image processor (Windows WIC registered by Zadur.App) for HEIC/WebP/TIFF/rescaling.
    /// </summary>
    public static ICoverImageProcessor? PlatformProcessor { get; set; }

    public static string? CoverPath(string bookDir, Manifest manifest)
    {
        if (string.IsNullOrWhiteSpace(manifest.Cover))
            return null;
        var full = Path.GetFullPath(Path.Combine(bookDir, manifest.Cover.Replace('/', Path.DirectorySeparatorChar)));
        return File.Exists(full) ? full : null;
    }

    public static string Write(string sourcePath, string bookDir, string? replacingRelative)
    {
        if (!File.Exists(sourcePath))
            throw new CoverException($"Die Bilddatei „{Path.GetFileName(sourcePath)}“ wurde nicht gefunden.");

        var raw = File.ReadAllBytes(sourcePath);
        var ext = Path.GetExtension(sourcePath).ToLowerInvariant();
        var size = GetPixelSize(raw) ?? PlatformProcessor?.GetPixelSize(raw);

        string targetRel;
        byte[] output;

        if (NativeFormats.Contains(ext) && size is not null && Math.Max(size.Value.Width, size.Value.Height) <= MaxPixels)
        {
            targetRel = ext == ".png" ? "assets/cover.png" : "assets/cover.jpg";
            output = (ext is ".jpg" or ".jpeg" ? WithoutLocation(raw) : null) ?? raw;
        }
        else if (PlatformProcessor is not null)
        {
            targetRel = "assets/cover.jpg";
            output = PlatformProcessor.ConvertToUprightJpeg(raw, MaxPixels, quality: 90);
        }
        else if (NativeFormats.Contains(ext))
        {
            targetRel = ext == ".png" ? "assets/cover.png" : "assets/cover.jpg";
            output = (ext is ".jpg" or ".jpeg" ? WithoutLocation(raw) : null) ?? raw;
        }
        else
        {
            throw new CoverException($"Das Bildformat „{ext}“ konnte nicht gelesen werden.");
        }

        var assetsDir = Path.Combine(bookDir, "assets");
        Directory.CreateDirectory(assetsDir);
        var targetPath = Path.GetFullPath(Path.Combine(bookDir, targetRel.Replace('/', Path.DirectorySeparatorChar)));
        File.WriteAllBytes(targetPath, output);

        if (!string.IsNullOrWhiteSpace(replacingRelative))
        {
            var oldPath = Path.GetFullPath(Path.Combine(bookDir, replacingRelative.Replace('/', Path.DirectorySeparatorChar)));
            if (!string.Equals(oldPath, targetPath, StringComparison.OrdinalIgnoreCase) && File.Exists(oldPath))
            {
                try { File.Delete(oldPath); } catch { /* ignore */ }
            }
        }

        return targetRel;
    }

    public static (int Width, int Height)? GetPixelSize(byte[] data)
    {
        // PNG header: 89 50 4E 47 0D 0A 1A 0A, IHDR width/height at offsets 16 and 20 (big-endian)
        if (data.Length >= 24 &&
            data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47)
        {
            var w = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(16, 4));
            var h = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(20, 4));
            if (w > 0 && h > 0) return (w, h);
        }

        // JPEG SOF marker scan
        if (data.Length >= 4 && data[0] == 0xFF && data[1] == 0xD8)
        {
            var pos = 2;
            while (pos + 4 <= data.Length)
            {
                while (pos < data.Length && data[pos] != 0xFF) pos++;
                while (pos < data.Length && data[pos] == 0xFF) pos++;
                if (pos >= data.Length) break;

                var marker = data[pos++];
                if (marker is 0xD8 or 0xD9 or 0x01 || (marker is >= 0xD0 and <= 0xD7))
                    continue;
                if (pos + 2 > data.Length) break;

                var segLen = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(pos, 2));
                if (segLen < 2 || pos + segLen > data.Length) break;

                // SOF0..SOF3, SOF5..SOF7, SOF9..SOF11, SOF13..SOF15
                if (marker is 0xC0 or 0xC1 or 0xC2 or 0xC3 or 0xC5 or 0xC6 or 0xC7
                    or 0xC9 or 0xCA or 0xCB or 0xCD or 0xCE or 0xCF)
                {
                    if (pos + 7 <= data.Length)
                    {
                        var h = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(pos + 3, 2));
                        var w = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(pos + 5, 2));
                        if (w > 0 && h > 0) return (w, h);
                    }
                    break;
                }

                pos += segLen;
            }
        }

        return null;
    }

    /// <summary>
    /// Losslessly removes GPS EXIF metadata (TIFF tag 0x8825) from JPEG APP1 segments.
    /// Returns null if the image has no GPS metadata so the original bytes stay untouched.
    /// </summary>
    public static byte[]? WithoutLocation(byte[] jpeg)
    {
        if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8)
            return null;

        byte[]? clone = null;
        var pos = 2;

        while (pos + 4 <= jpeg.Length)
        {
            if (jpeg[pos] != 0xFF) break;
            while (pos < jpeg.Length && jpeg[pos] == 0xFF) pos++;
            if (pos >= jpeg.Length) break;

            var marker = jpeg[pos++];
            if (marker is 0xD9 or 0xDA) break; // EOI or SOS (image data begins)
            if (pos + 2 > jpeg.Length) break;

            var segLen = BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(pos, 2));
            if (segLen < 2 || pos + segLen > jpeg.Length) break;

            // APP1 Exif\0\0
            if (marker == 0xE1 && segLen >= 16 &&
                jpeg[pos + 2] == (byte)'E' && jpeg[pos + 3] == (byte)'x' &&
                jpeg[pos + 4] == (byte)'i' && jpeg[pos + 5] == (byte)'f' &&
                jpeg[pos + 6] == 0 && jpeg[pos + 7] == 0)
            {
                var tiffStart = pos + 8;
                var tiffLen = segLen - 8;
                if (HasGpsTag(jpeg.AsSpan(tiffStart, tiffLen)))
                {
                    clone ??= (byte[])jpeg.Clone();
                    ZeroGpsTag(clone.AsSpan(tiffStart, tiffLen));
                }
            }

            pos += segLen;
        }

        return clone;
    }

    private static bool HasGpsTag(ReadOnlySpan<byte> tiff)
    {
        if (tiff.Length < 8) return false;
        var little = tiff[0] == (byte)'I' && tiff[1] == (byte)'I';
        var big = tiff[0] == (byte)'M' && tiff[1] == (byte)'M';
        if (!little && !big) return false;

        var ifdOffset = ReadU32(tiff[4..], little);
        if (ifdOffset > (uint)tiff.Length - 2) return false;

        var count = ReadU16(tiff[(int)ifdOffset..], little);
        var entryPos = (int)ifdOffset + 2;
        for (var i = 0; i < count && entryPos + 12 <= tiff.Length; i++, entryPos += 12)
        {
            if (ReadU16(tiff[entryPos..], little) == 0x8825)
                return true;
        }
        return false;
    }

    private static void ZeroGpsTag(Span<byte> tiff)
    {
        var little = tiff[0] == (byte)'I';
        var ifdOffset = (int)ReadU32(tiff[4..], little);
        if (ifdOffset < 0 || ifdOffset + 2 > tiff.Length) return;

        var count = ReadU16(tiff[ifdOffset..], little);
        var entryPos = ifdOffset + 2;
        var kept = new List<byte[]>();

        for (var i = 0; i < count && entryPos + 12 <= tiff.Length; i++, entryPos += 12)
        {
            var tag = ReadU16(tiff[entryPos..], little);
            if (tag == 0x8825)
            {
                // Zero out the GPS sub-IFD region itself if it points inside this TIFF block
                var gpsOffset = (int)ReadU32(tiff[(entryPos + 8)..], little);
                if (gpsOffset > 0 && gpsOffset + 2 <= tiff.Length)
                {
                    var gpsCount = ReadU16(tiff[gpsOffset..], little);
                    var gpsEnd = Math.Min(tiff.Length, gpsOffset + 2 + gpsCount * 12 + 4);
                    // Zero value payloads pointed to by GPS entries too
                    var gp = gpsOffset + 2;
                    for (var j = 0; j < gpsCount && gp + 12 <= tiff.Length; j++, gp += 12)
                    {
                        var type = ReadU16(tiff[(gp + 2)..], little);
                        var cnt = (int)ReadU32(tiff[(gp + 4)..], little);
                        var byteSize = cnt * TiffTypeSize(type);
                        if (byteSize > 4)
                        {
                            var valOff = (int)ReadU32(tiff[(gp + 8)..], little);
                            if (valOff > 0 && valOff + byteSize <= tiff.Length)
                                tiff.Slice(valOff, byteSize).Clear();
                        }
                    }
                    tiff[gpsOffset..gpsEnd].Clear();
                }
                continue;
            }
            kept.Add(tiff.Slice(entryPos, 12).ToArray());
        }

        // Preserve next-IFD pointer
        var nextIfdPos = ifdOffset + 2 + count * 12;
        uint nextIfd = nextIfdPos + 4 <= tiff.Length ? ReadU32(tiff[nextIfdPos..], little) : 0;

        // Rewrite IFD0 without the GPS entry
        WriteU16(tiff[ifdOffset..], (ushort)kept.Count, little);
        var writePos = ifdOffset + 2;
        foreach (var entry in kept)
        {
            entry.CopyTo(tiff.Slice(writePos, 12));
            writePos += 12;
        }
        if (writePos + 4 <= tiff.Length)
        {
            WriteU32(tiff[writePos..], nextIfd, little);
            writePos += 4;
        }
        if (nextIfdPos + 4 <= tiff.Length && writePos < nextIfdPos + 4)
            tiff[writePos..(nextIfdPos + 4)].Clear();
    }

    private static int TiffTypeSize(ushort type) => type switch
    {
        1 or 2 or 6 or 7 => 1,
        3 or 8 => 2,
        4 or 9 or 11 => 4,
        5 or 10 or 12 => 8,
        _ => 1
    };

    private static ushort ReadU16(ReadOnlySpan<byte> s, bool little) =>
        little ? BinaryPrimitives.ReadUInt16LittleEndian(s) : BinaryPrimitives.ReadUInt16BigEndian(s);

    private static uint ReadU32(ReadOnlySpan<byte> s, bool little) =>
        little ? BinaryPrimitives.ReadUInt32LittleEndian(s) : BinaryPrimitives.ReadUInt32BigEndian(s);

    private static void WriteU16(Span<byte> s, ushort v, bool little)
    {
        if (little) BinaryPrimitives.WriteUInt16LittleEndian(s, v);
        else BinaryPrimitives.WriteUInt16BigEndian(s, v);
    }

    private static void WriteU32(Span<byte> s, uint v, bool little)
    {
        if (little) BinaryPrimitives.WriteUInt32LittleEndian(s, v);
        else BinaryPrimitives.WriteUInt32BigEndian(s, v);
    }
}
