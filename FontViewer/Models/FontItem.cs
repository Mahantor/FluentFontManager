using System.IO;
using Microsoft.UI.Xaml;

namespace FontViewer.Models;

public sealed class FontItem
{
    public required string FamilyName { get; init; }
    /// <summary>Cut of the family, e.g. Regular or Bold Italic. Never empty.</summary>
    public required string Style { get; init; }
    public required string FilePath { get; init; }
    public required long FileSize { get; init; }

    /// <summary>False when the file has no A-Z/a-z glyphs, so a Latin sample is not its own work.</summary>
    public bool HasLatin { get; init; } = true;

    public string CoverageNote => HasLatin ? "" : "Latin: not in this font";

    public Visibility CoverageVisibility =>
        HasLatin ? Visibility.Collapsed : Visibility.Visible;

    public string FileName => Path.GetFileName(FilePath);

    public string FolderName => Path.GetFileName(Path.GetDirectoryName(FilePath)) ?? "";

    /// <summary>Same family and same cut in another file: one of them is a duplicate.</summary>
    public string DupKey => (FamilyName + "\0" + Style).ToLowerInvariant();

    public string FileSizeText => FileSize switch
    {
        >= 1024 * 1024 => $"{FileSize / (1024.0 * 1024.0):0.0} MB",
        >= 1024 => $"{FileSize / 1024.0:0} KB",
        _ => $"{FileSize} B",
    };

    public static FontItem Create(string familyName, string style, string path, long size, bool hasLatin) => new()
    {
        FamilyName = familyName,
        Style = style,
        FilePath = path,
        FileSize = size,
        HasLatin = hasLatin,
    };
}
