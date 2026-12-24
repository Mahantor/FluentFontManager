using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace FontViewer.Preview;

/// <summary>Style flags applied by GDI (real underline/strikeout glyphs, not overlays).</summary>
[Flags]
public enum PreviewStyle
{
    None = 0,
    Bold = 1,
    Italic = 2,
    Underline = 4,
    Strikeout = 8,
}

public sealed class PreviewRequest
{
    /// <summary>Font file whose own face is painted into the preview.</summary>
    public required string FilePath { get; init; }
    /// <summary>Face to prefer when the file contains several. May be null.</summary>
    public string? FamilyHint { get; init; }
    /// <summary>Drawn when <see cref="FilePath"/> cannot be loaded at all.</summary>
    public required string FallbackFamily { get; init; }
    /// <summary>
    /// What the file actually contains. When it does not cover part of <see cref="Text"/>, those
    /// tokens are painted dimmed in <see cref="FallbackFamily"/> instead of silently by whatever
    /// face GDI substitutes.
    /// </summary>
    public FontCmap? Coverage { get; init; }
    public required string Text { get; init; }
    public required float EmPixels { get; init; }
    public PreviewStyle Style { get; init; }
    public required int WidthPixels { get; init; }
    public int MaxLines { get; init; } = 3;
    public uint BackArgb { get; init; }
    public uint TextArgb { get; init; }
    public int TopPaddingPixels { get; init; }
    public int BottomPaddingPixels { get; init; }
}

public sealed class PreviewResult
{
    public required int Width { get; init; }
    public required int Height { get; init; }
    /// <summary>Top-down BGRA8 rows, stride = Width * 4.</summary>
    public required byte[] Bgra { get; init; }
}

/// <summary>
/// Lays out and paints one text block with GDI+ (<see cref="Graphics.DrawString"/> with
/// <see cref="TextRenderingHint.AntiAliasGridFit"/>, which shapes and reverses Persian runs and
/// smooths the outlines; GDI's TextRenderer cannot be asked to smooth onto a memory bitmap).
///
/// The face comes from the font file itself through PrivateFontCollection. Resolving a face by
/// family name is not usable here: GDI+ answers an unknown name with a substitute font instead of
/// throwing (measured on a real 250-file Persian collection: 206 of them came back as Microsoft
/// Sans Serif, pixel-identical to each other), and a file registered with AddFontResourceEx is
/// still not reachable by name from this process. A private collection is per-file, cannot be
/// confused by a same-named family that another program registered, and is fed from a pinned
/// in-memory copy because AddFontFile would keep the file mapped for the whole process and then
/// the file could never be deleted.
/// Call from one thread (the UI thread); the scratch surface is static.
/// </summary>
public static class GdiTextPainter
{
    private static readonly object Gate = new();
    private static Bitmap? _scratchBitmap;
    private static Graphics? _scratchGraphics;

    public static PreviewResult? Render(PreviewRequest r)
    {
        var gdiStyle = ToGdiStyle(r.Style);

        Font? font = TryCreateFontFromFile(r.FilePath, r.FamilyHint, r.EmPixels, gdiStyle,
            out FaceLease? face);
        if (font == null)
        {
            font = TryCreateFontByName(r.FallbackFamily, r.EmPixels, gdiStyle);
            if (font == null) { face?.Dispose(); return null; }
        }

        using (face)
        using (font)
        {
            string text = Clean(r.Text);

            // Part of the sample is not in this font: paint that part where the font cannot
            // follow, rather than letting GDI draw it in some other family's disguise.
            if (r.Coverage != null && !r.Coverage.CoversAll(text))
                return RenderMarked(r, font, text);

            // GDI (TextRenderer) rasterizes onto a memory bitmap with no smoothing at all - measured
            // zero mid-tone pixels per glyph edge - while GDI+ DrawString honours AntiAliasGridFit and
            // produces 38% mid-tone edges with no subpixel colour fringing. DrawString shapes Persian
            // correctly too, so it is used for both measuring and painting.
            lock (Gate)
            {
                Graphics g = Scratch();
                using var fmt = new StringFormat();
                // DrawString defaults to a left-to-right paragraph, which would pin an RTL sample to
                // the left edge; TextRenderer used to take the reading order from the text itself.
                if (StartsRtl(text)) fmt.FormatFlags |= StringFormatFlags.DirectionRightToLeft;
                int maxHeight = Math.Max(1, font.Height) * Math.Max(1, r.MaxLines);

                SizeF size = g.MeasureString(text, font,
                    new SizeF(r.WidthPixels, maxHeight * 4f), fmt);

                // Cap at MaxLines: keep the share of characters that fits, then re-measure.
                for (int guard = 0; size.Height > maxHeight && guard < 5; guard++)
                {
                    double keep = Math.Clamp((double)maxHeight / size.Height, 0.05, 0.9);
                    int chars = Math.Max(8, (int)(text.Length * keep) - 2);
                    if (chars >= text.Length) break;
                    text = string.Concat(text.AsSpan(0, chars), "…");
                    size = g.MeasureString(text, font,
                        new SizeF(r.WidthPixels, maxHeight * 4f), fmt);
                }

                int height = Math.Max(8, (int)Math.Ceiling(size.Height)
                                          + r.TopPaddingPixels + r.BottomPaddingPixels);
                using var bmp = new Bitmap(r.WidthPixels, height, PixelFormat.Format32bppArgb);
                using (var gr = Graphics.FromImage(bmp))
                {
                    gr.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    gr.Clear(Color.FromArgb(
                        (int)(r.BackArgb >> 24 & 0xFF), (int)(r.BackArgb >> 16 & 0xFF),
                        (int)(r.BackArgb >> 8 & 0xFF), (int)(r.BackArgb & 0xFF)));

                    using var brush = new SolidBrush(Color.FromArgb(
                        (int)(r.TextArgb >> 24 & 0xFF), (int)(r.TextArgb >> 16 & 0xFF),
                        (int)(r.TextArgb >> 8 & 0xFF), (int)(r.TextArgb & 0xFF)));

                    gr.DrawString(text, font, brush,
                        new RectangleF(0, r.TopPaddingPixels, r.WidthPixels,
                            Math.Max(1, height - r.TopPaddingPixels)), fmt);
                }

                return new PreviewResult
                {
                    Width = r.WidthPixels,
                    Height = height,
                    Bgra = CopyPixels(bmp),
                };
            }
        }
    }

    /// <summary>
    /// Token-by-token layout used when the file lacks glyphs for part of the sample. Covered tokens
    /// are painted with the file's face; the rest with the fallback face and dimmed, so the boundary
    /// is visible without any extra mark under the word. Words are placed in logical order, right-to-left when the sample
    /// starts with an RTL letter, which reproduces what Uniscribe does for a single-direction
    /// paragraph with a foreign tail.
    /// </summary>
    private static PreviewResult? RenderMarked(PreviewRequest r, Font fileFont, string text)
    {
        Font? markFont = TryCreateFontByName(r.FallbackFamily, r.EmPixels, ToGdiStyle(r.Style));
        if (markFont == null) return null;

        using (markFont)
        {
            Color back = FromArgb(r.BackArgb);
            Color ink = FromArgb(r.TextArgb);
            Color dim = Color.FromArgb(ink.A,
                (int)(ink.R + (back.R - ink.R) * 0.55f),
                (int)(ink.G + (back.G - ink.G) * 0.55f),
                (int)(ink.B + (back.B - ink.B) * 0.55f));

            var placed = new List<(string Word, bool Missing, int X, int W, int Line)>();

            lock (Gate)
            {
                Graphics g = Scratch();
                using var fmt = new StringFormat();
                int lineHeight = Math.Max(fileFont.Height, markFont.Height);
                bool rtl = StartsRtl(text);
                int line = 0, cursor = 0;

                int WidthOf(string word, Font font) =>
                    (int)Math.Ceiling(g.MeasureString(word, font,
                        new SizeF(8192, lineHeight * 2f), fmt).Width);

                foreach ((string word, bool missing) in SplitTokens(text, r.Coverage!))
                {
                    Font font = missing ? markFont : fileFont;
                    int width = WidthOf(word, font);

                    if (cursor > 0 && cursor + width > r.WidthPixels)
                    {
                        if (line + 1 >= r.MaxLines)
                        {
                            int dots = WidthOf("…", font);
                            placed.Add(("…", missing, cursor, dots, line));
                            break;
                        }
                        line++;
                        cursor = 0;
                    }
                    placed.Add((word, missing, cursor, width, line));
                    cursor += width;
                }

                int height = Math.Max(8, (line + 1) * lineHeight
                    + r.TopPaddingPixels + r.BottomPaddingPixels);
                using var bmp = new Bitmap(r.WidthPixels, height, PixelFormat.Format32bppArgb);
                using var gr = Graphics.FromImage(bmp);
                gr.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                gr.Clear(back);
                using var inkBrush = new SolidBrush(ink);
                using var dimBrush = new SolidBrush(dim);

                foreach (var (word, missing, x, width, ln) in placed)
                {
                    int left = rtl ? Math.Max(0, r.WidthPixels - x - width) : x;
                    int top = r.TopPaddingPixels + ln * lineHeight;
                    gr.DrawString(word, missing ? markFont : fileFont,
                        missing ? dimBrush : inkBrush, new PointF(left, top), fmt);
                }

                return new PreviewResult
                {
                    Width = r.WidthPixels,
                    Height = height,
                    Bgra = CopyPixels(bmp),
                };
            }
        }
    }

    private static IEnumerable<(string Word, bool Missing)> SplitTokens(string text, FontCmap coverage)
    {
        int i = 0;
        while (i < text.Length)
        {
            int j = text.IndexOf(' ', i);
            string word = j < 0 ? text[i..] : text.Substring(i, j - i + 1);
            bool missing = false;
            foreach (char c in word)
                if (!char.IsWhiteSpace(c) && !coverage.Covers(c)) { missing = true; break; }
            yield return (word, missing);
            if (j < 0) yield break;
            i = j + 1;
        }
    }

    private static bool StartsRtl(string text)
    {
        foreach (char c in text)
        {
            if (c is >= '؀' and <= 'ۿ') return true;   // Arabic block
            if (char.IsLetter(c)) return false;
        }
        return false;
    }

    private static Color FromArgb(uint argb) => Color.FromArgb(
        (int)(argb >> 24 & 0xFF), (int)(argb >> 16 & 0xFF), (int)(argb >> 8 & 0xFF), (int)(argb & 0xFF));

    /// <summary>
    /// Loads the face that <paramref name="path"/> really contains. <paramref name="face"/> is
    /// returned even on failure paths that produced a collection, and must outlive the font.
    ///
    /// The bytes are read into memory and pinned rather than handed to AddFontFile: AddFontFile
    /// memory-maps the file and keeps that mapping for the life of the process, so a file that was
    /// previewed even once could never be deleted (SHFileOperationW answered DE_INVALIDFILES, 0x7C).
    /// AddMemoryFont holds no file handle at all, and measured shaping output is identical.
    /// </summary>
    private static Font? TryCreateFontFromFile(string path, string? familyHint, float emPixels,
        FontStyle style, out FaceLease? face)
    {
        face = null;
        byte[] data;
        try
        {
            data = File.ReadAllBytes(path);
        }
        catch
        {
            return null;
        }

        PrivateFontCollection pfc = new();
        GCHandle pin = default;
        try
        {
            pin = GCHandle.Alloc(data, GCHandleType.Pinned);
            pfc.AddMemoryFont(pin.AddrOfPinnedObject(), data.Length);
        }
        catch
        {
            // Not a face GDI+ can load (corrupt, WOFF, ...).
            if (pin.IsAllocated) pin.Free();
            pfc.Dispose();
            return null;
        }

        try
        {
            FontFamily[] families = pfc.Families;
            if (families.Length == 0) throw new InvalidOperationException("no face in file");

            FontFamily chosen = families[0];
            if (familyHint != null)
                foreach (var f in families)
                    if (string.Equals(f.Name, familyHint, StringComparison.OrdinalIgnoreCase))
                    { chosen = f; break; }

            Font font = new(chosen, emPixels, style, GraphicsUnit.Pixel);
            face = new FaceLease(pfc, pin);
            return font;
        }
        catch
        {
            pfc.Dispose();
            pin.Free();
            return null;
        }
    }

    /// <summary>A private font collection plus the pinned buffer its face reads from.</summary>
    private sealed class FaceLease : IDisposable
    {
        private readonly PrivateFontCollection _collection;
        private GCHandle _pin;

        public FaceLease(PrivateFontCollection collection, GCHandle pin)
        {
            _collection = collection;
            _pin = pin;
        }

        public void Dispose()
        {
            _collection.Dispose();
            if (_pin.IsAllocated) _pin.Free();
        }
    }

    private static Font? TryCreateFontByName(string family, float emPixels, FontStyle style)
    {
        try
        {
            // FontFamily is the strict lookup: unlike new Font(...), which quietly substitutes
            // another family, it throws when GDI has no such face.
            using var ff = new FontFamily(family);
            if (!ff.IsStyleAvailable(style)) return null;
            return new Font(ff, emPixels, style, GraphicsUnit.Pixel);
        }
        catch
        {
            return null;
        }
    }

    private static FontStyle ToGdiStyle(PreviewStyle style)
    {
        var result = FontStyle.Regular;
        if (style.HasFlag(PreviewStyle.Bold)) result |= FontStyle.Bold;
        if (style.HasFlag(PreviewStyle.Italic)) result |= FontStyle.Italic;
        if (style.HasFlag(PreviewStyle.Underline)) result |= FontStyle.Underline;
        if (style.HasFlag(PreviewStyle.Strikeout)) result |= FontStyle.Strikeout;
        return result;
    }

    private static string Clean(string text)
    {
        if (string.IsNullOrEmpty(text)) return " ";
        return text.IndexOf('\0') >= 0 ? text.Replace('\0', ' ') : text;
    }

    private static Graphics Scratch()
    {
        if (_scratchGraphics != null) return _scratchGraphics;
        _scratchBitmap ??= new Bitmap(64, 64, PixelFormat.Format32bppArgb);
        _scratchGraphics = Graphics.FromImage(_scratchBitmap);
        return _scratchGraphics;
    }

    private static byte[] CopyPixels(Bitmap source)
    {
        int rowBytes = source.Width * 4;
        byte[] pixels = new byte[rowBytes * source.Height];
        var data = source.LockBits(new Rectangle(0, 0, source.Width, source.Height),
            ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            if (data.Stride == rowBytes)
            {
                Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
            }
            else
            {
                for (int y = 0; y < source.Height; y++)
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), pixels, y * rowBytes, rowBytes);
            }
        }
        finally
        {
            source.UnlockBits(data);
        }
        return pixels;
    }
}
