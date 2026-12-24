using FontViewer.Models;
using FontViewer.Preview;

namespace FontViewer.Services;

/// <summary>
/// Shared font-file discovery. The folder tabs stream their list through
/// <see cref="FontScanner"/>; the duplicate and organize commands need everything at once, so they
/// use <see cref="CollectAsync"/>. Subfolders are included, which keeps a folder that has been
/// organized into per-family subfolders fully visible.
/// </summary>
public static class FontCatalog
{
    private static readonly string[] AllowedExtensions = { ".ttf", ".otf", ".ttc", ".otc" };
    private const int MaxDepth = 8;

    public static bool IsFontFile(string path) =>
        AllowedExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    public static List<FontItem> Collect(string folder, CancellationToken ct = default)
    {
        var items = new List<FontItem>();
        foreach (string file in EnumerateFiles(folder, 0))
        {
            ct.ThrowIfCancellationRequested();
            items.AddRange(ReadItems(file));
        }
        SortByFamily(items);
        return items;
    }

    public static Task<List<FontItem>> CollectAsync(string folder, CancellationToken ct) =>
        Task.Run(() => Collect(folder, ct), ct);

    /// <summary>
    /// Depth-first walk with a depth cap: a junction pointing back up the tree would otherwise be
    /// followed forever.
    /// </summary>
    public static IEnumerable<string> EnumerateFontFiles(string folder) => EnumerateFiles(folder, 0);

    private static IEnumerable<string> EnumerateFiles(string folder, int depth)
    {
        if (depth > MaxDepth) yield break;
        string[] dirs, files;
        try
        {
            dirs = Directory.GetDirectories(folder);
            files = Directory.GetFiles(folder);
        }
        catch
        {
            yield break;
        }

        foreach (string file in files)
            if (IsFontFile(file)) yield return file;
        foreach (string dir in dirs)
            foreach (string nested in EnumerateFiles(dir, depth + 1))
                yield return nested;
    }

    /// <summary>Every face a file declares. Unreadable files contribute nothing.</summary>
    public static List<FontItem> ReadItems(string file)
    {
        var result = new List<FontItem>();
        try
        {
            var faces = FontNameReader.ReadFaces(file);
            if (faces.Count == 0) return result;
            long size = new FileInfo(file).Length;
            bool hasLatin = FontCmap.TryOpen(file)?.HasFullLatinAlphabet ?? true;
            foreach (var face in faces)
                result.Add(FontItem.Create(face.Family, face.Style, file, size, hasLatin));
        }
        catch
        {
            // Skip unreadable file, keep scanning.
        }
        return result;
    }

    public static void SortByFamily(List<FontItem> items) =>
        items.Sort((a, b) =>
        {
            int c = string.Compare(a.FamilyName, b.FamilyName, StringComparison.OrdinalIgnoreCase);
            return c != 0 ? c : string.Compare(a.Style, b.Style, StringComparison.OrdinalIgnoreCase);
        });
}
