using System.Buffers.Binary;
using System.Text;

namespace FontViewer.Preview;

/// <summary>
/// Character coverage read from a font file's cmap table.
///
/// Needed because GDI answers a missing glyph by quietly drawing some other family's glyph, which is
/// indistinguishable from the font's own work in a preview. Most legacy Persian collections have no
/// Latin at all (measured on the user's folder: 698 of 1115 ttf/otf files lack at least one A-Z/a-z
/// letter), so the Latin tail of a sample string is drawn by a substitute face and looks the same on
/// every card.
///
/// Only the cmap table is read off disk, so this stays cheap enough to run per scanned file.
/// The first face of a collection is the one described, matching how the preview is painted.
/// </summary>
public sealed class FontCmap
{
    private readonly byte[] _table;

    private FontCmap(byte[] table) => _table = table;

    public static FontCmap? TryOpen(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 0x4000, FileOptions.SequentialScan);
            if (fs.Length < 16) return null;

            byte[] head = new byte[16];
            fs.ReadExactly(head);
            int start = 0;
            if (Tag(head, 0) == "ttcf")
            {
                // ttcf: tag(4) version(4) numFonts(4), then the font-offset array from byte 12.
                fs.Position = 12;
                byte[] first = new byte[4];
                fs.ReadExactly(first);
                start = (int)BinaryPrimitives.ReadUInt32BigEndian(first);
            }

            fs.Position = start + 4;
            byte[] count = new byte[2];
            fs.ReadExactly(count);
            ushort numTables = BinaryPrimitives.ReadUInt16BigEndian(count);
            if (numTables == 0 || numTables > 256) return null;

            // Table records start at offset 12 of the sfnt, not right after numTables.
            fs.Position = start + 12;
            byte[] dir = new byte[numTables * 16];
            fs.ReadExactly(dir);
            for (int i = 0; i < numTables; i++)
            {
                int rec = i * 16;
                if (Tag(dir, rec) != "cmap") continue;
                long off = BinaryPrimitives.ReadUInt32BigEndian(dir.AsSpan(rec + 8));
                int len = (int)BinaryPrimitives.ReadUInt32BigEndian(dir.AsSpan(rec + 12));
                if (len is < 4 or > 4_000_000 || off + len > fs.Length) return null;
                byte[] table = new byte[len];
                fs.Position = off;
                fs.ReadExactly(table);
                return new FontCmap(table);
            }
        }
        catch
        {
            // Not a readable sfnt, or no cmap: caller treats it as "no coverage information".
        }
        return null;
    }

    static string Tag(byte[] d, int o) => o + 4 <= d.Length ? Encoding.ASCII.GetString(d, o, 4) : "????";

    public bool Covers(char ch) => Lookup(ch) > 0;

    /// <summary>True when every A-Z / a-z letter has a glyph; drives the card's coverage note.</summary>
    public bool HasFullLatinAlphabet
    {
        get
        {
            for (char c = 'A'; c <= 'Z'; c++) if (!Covers(c)) return false;
            for (char c = 'a'; c <= 'z'; c++) if (!Covers(c)) return false;
            return true;
        }
    }

    /// <summary>Whether the text needs anything this file cannot draw. Whitespace is ignored.</summary>
    public bool CoversAll(string text)
    {
        foreach (char ch in text)
            if (!char.IsWhiteSpace(ch) && !Covers(ch)) return false;
        return true;
    }

    int Lookup(int cp)
    {
        byte[] d = _table;
        if (d.Length < 4) return 0;
        ushort num = BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(2));
        if (num > 64) return 0;
        for (int i = 0; i < num; i++)
        {
            int rec = 4 + i * 8;
            if (rec + 8 > d.Length) break;
            ushort plat = BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(rec));
            ushort enc = BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(rec + 2));
            if (plat != 3 || (enc != 1 && enc != 10)) continue;
            int sub = (int)BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(rec + 4));
            if (sub + 4 > d.Length) break;
            ushort format = BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(sub));
            int gid = format switch
            {
                4 => Lookup4(sub, cp),
                12 => Lookup12(sub, cp),
                _ => 0,
            };
            if (gid > 0) return gid;
        }
        return 0;
    }

    int Lookup4(int sub, int cp)
    {
        byte[] d = _table;
        if (cp > 0xFFFF || sub + 14 > d.Length) return 0;
        ushort segX2 = BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(sub + 6));
        int seg = segX2 / 2;
        if (seg is <= 0 or > 4096 || sub + 20 + segX2 * 4 > d.Length) return 0;
        int endA = sub + 14, startA = sub + 16 + segX2, deltaA = sub + 18 + segX2 * 2, rangeA = sub + 20 + segX2 * 3;
        for (int i = 0; i < seg; i++)
        {
            ushort end = BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(endA + i * 2));
            if (cp > end) continue;
            ushort start = BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(startA + i * 2));
            if (cp < start) return 0;
            short delta = BinaryPrimitives.ReadInt16BigEndian(d.AsSpan(deltaA + i * 2));
            ushort ro = BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(rangeA + i * 2));
            if (ro == 0) return (cp + delta) & 0xFFFF;
            int gi = rangeA + i * 2 + ro + (cp - start) * 2;
            if (gi + 2 > d.Length) return 0;
            ushort g = BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(gi));
            return g == 0 ? 0 : (g + delta) & 0xFFFF;
        }
        return 0;
    }

    int Lookup12(int sub, int cp)
    {
        byte[] d = _table;
        if (sub + 16 > d.Length) return 0;
        uint n = BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(sub + 12));
        if (n > 100_000 || sub + 16 + (long)n * 12 > d.Length) return 0;
        for (int i = 0; i < n; i++)
        {
            int rec = sub + 16 + (int)i * 12;
            uint s0 = BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(rec));
            uint e0 = BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(rec + 4));
            uint sg = BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(rec + 8));
            if (cp >= s0 && cp <= e0) return (int)(sg + (uint)(cp - s0));
        }
        return 0;
    }
}
