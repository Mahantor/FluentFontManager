using System.Buffers.Binary;
using System.Text;

namespace FontViewer.Services;

/// <summary>A single face inside a font file: what it is called and which cut of it it is.</summary>
public readonly record struct FontFace(string Family, string Style);

/// <summary>
/// Reads family (nameID 1/16) and subfamily (nameID 2/17) names from sfnt fonts (TTF/OTF/TTC/OTC)
/// by parsing the 'name' table directly. No GDI/DirectWrite registration happens,
/// so scanning thousands of files stays cheap and side-effect free.
/// sfnt is big-endian.
/// </summary>
public static class FontNameReader
{
    public static List<FontFace> ReadFaces(string path)
    {
        var result = new List<FontFace>();
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 0x4000, FileOptions.SequentialScan);
            if (fs.Length < 16) return result;
            byte[] buf = new byte[Math.Min(fs.Length, 1 << 20)];
            fs.ReadAtLeast(buf, 12, throwOnEndOfStream: false);

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (TagAt(buf, 0) == "ttcf")
            {
                fs.ReadAtLeast(buf, 16, throwOnEndOfStream: false);
                uint numFonts = BinaryPrimitives.ReadUInt32BigEndian(buf.AsSpan(12));
                for (int i = 0; i < numFonts && i < 512; i++)
                {
                    Ensure(fs, buf, 16 + (i + 1) * 4);
                    int fontStart = (int)BinaryPrimitives.ReadUInt32BigEndian(buf.AsSpan(16 + i * 4));
                    FontFace? f = ReadOneFace(fs, buf, fontStart);
                    if (f != null && seen.Add(f.Value.Family + "\0" + f.Value.Style)) result.Add(f.Value);
                }
            }
            else
            {
                FontFace? f = ReadOneFace(fs, buf, 0);
                if (f != null) result.Add(f.Value);
            }
        }
        catch
        {
            // Unreadable/corrupt font: caller skips it.
        }
        return result;
    }

    static FontFace? ReadOneFace(FileStream fs, byte[] buf, int fontStart)
    {
        Ensure(fs, buf, fontStart + 12);
        ushort numTables = BinaryPrimitives.ReadUInt16BigEndian(buf.AsSpan(fontStart + 4));
        Ensure(fs, buf, fontStart + 12 + numTables * 16);

        long nameOffset = -1, nameLength = -1;
        for (int i = 0; i < numTables; i++)
        {
            int rec = fontStart + 12 + i * 16;
            if (TagAt(buf, rec) == "name")
            {
                nameOffset = BinaryPrimitives.ReadUInt32BigEndian(buf.AsSpan(rec + 8));
                nameLength = BinaryPrimitives.ReadUInt32BigEndian(buf.AsSpan(rec + 12));
                break;
            }
        }
        if (nameOffset < 0 || nameLength < 6 || nameOffset + nameLength > fs.Length) return null;

        byte[] head = new byte[6];
        fs.Position = nameOffset;
        if (!ReadAll(fs, head, 6)) return null;
        ushort nameVersion = BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(0));
        ushort count = BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(2));
        ushort storage = BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(4));
        int recSize = nameVersion == 1 ? 14 : 12;

        byte[] records = new byte[count * recSize];
        if (!ReadAll(fs, records, records.Length)) return null;

        byte[] storageBytes = new byte[(int)Math.Clamp(nameLength - storage, 0, 256 * 1024)];
        fs.Position = nameOffset + storage;
        int got = fs.ReadAtLeast(storageBytes, storageBytes.Length, throwOnEndOfStream: false);

        // Typographic names (16/17) split family from weight, which the legacy pair folds together
        // ("Bardia Bold" as family "Bardia Bold", style "Regular"), so they win when present.
        var windows = new string?[18];
        var mac = new string?[18];
        for (int i = 0; i < count; i++)
        {
            int r = i * recSize;
            ushort platform = BinaryPrimitives.ReadUInt16BigEndian(records.AsSpan(r));
            ushort encoding = BinaryPrimitives.ReadUInt16BigEndian(records.AsSpan(r + 2));
            ushort nameId = BinaryPrimitives.ReadUInt16BigEndian(records.AsSpan(r + 6));
            ushort strLen = BinaryPrimitives.ReadUInt16BigEndian(records.AsSpan(r + 8));
            ushort strOff = BinaryPrimitives.ReadUInt16BigEndian(records.AsSpan(r + 10));
            if (nameId is not (1 or 2 or 16 or 17)) continue;
            if (strOff + (int)strLen > got) continue;

            string?[] slot = platform switch
            {
                3 when encoding is 1 or 10 => windows,
                1 when encoding == 0 => mac,
                _ => null!,
            };
            if (slot == null || slot[nameId] != null) continue;
            slot[nameId] = (platform == 3
                    ? Encoding.BigEndianUnicode.GetString(storageBytes, strOff, strLen).Split('\0')[0]
                    : Encoding.Latin1.GetString(storageBytes, strOff, strLen))
                .Trim();
        }

        string? family = Pick(windows, mac, 16) ?? Pick(windows, mac, 1);
        if (string.IsNullOrWhiteSpace(family)) return null;
        string? style = Pick(windows, mac, 17) ?? Pick(windows, mac, 2);
        return new FontFace(family.Trim(), string.IsNullOrWhiteSpace(style) ? "Regular" : style.Trim());
    }

    static string? Pick(string?[] windows, string?[] mac, int nameId)
    {
        if (!string.IsNullOrWhiteSpace(windows[nameId])) return windows[nameId];
        return string.IsNullOrWhiteSpace(mac[nameId]) ? null : mac[nameId];
    }

    /// <summary>Grow-free: fills buf[0..count) from file start; throws if count exceeds buf.</summary>
    static void Ensure(FileStream fs, byte[] buf, int count)
    {
        if (count > buf.Length) throw new InvalidDataException("font header too large");
        fs.Position = 0;
        if (fs.ReadAtLeast(buf, count, throwOnEndOfStream: false) < count)
            throw new EndOfStreamException();
    }

    static bool ReadAll(FileStream fs, byte[] buffer, int count)
    {
        try
        {
            fs.ReadExactly(buffer.AsSpan(0, count));
            return true;
        }
        catch (EndOfStreamException)
        {
            return false;
        }
    }

    static string TagAt(byte[] buf, int offset) => Encoding.ASCII.GetString(buf, offset, 4);
}
