using System.Text.Json;
using FontViewer.Models;

namespace FontViewer.Services;

/// <summary>A family folder and the files that would move into it.</summary>
public sealed class OrganizeGroup
{
    public required string Family { get; init; }
    public required string FolderName { get; init; }
    public required List<string> Paths { get; init; }

    /// <summary>Where the files already sit, for a group that merges existing family folders.</summary>
    public List<string> SourceFolders { get; init; } = new();
}

/// <summary>Everything the organize command would do, before it does it.</summary>
public sealed class OrganizePlan
{
    public required string SourceFolder { get; init; }
    public required List<OrganizeGroup> Groups { get; init; }
    public int FileCount => Groups.Sum(g => g.Paths.Count);
}

/// <summary>One move, kept in the journal so the whole batch can be walked back.</summary>
public sealed record MoveRecord(string From, string To);

/// <summary>What was organized where, written to disk before the first file moves.</summary>
public sealed class OrganizeJournal
{
    public string Folder { get; set; } = "";
    public List<MoveRecord> Moves { get; set; } = new();
}

/// <summary>
/// Sorts the loose font files of a folder into one subfolder per family, so every cut of a family
/// (Regular, Italic, Bold...) ends up together.
///
/// Two things decide the family a file belongs to: the name table, with the weight words that end
/// it removed — Persian fonts ship "AbdoLine-Heavy" and "AbdoLine-Light" as two families but they
/// are one typeface — and, for files already inside a subfolder, that subfolder's own name, which
/// lets an earlier run that split by weight be merged back into a single family folder.
///
/// Only the chosen folder and its direct subfolders are read: a deeper tree the user built by hand
/// is never flattened. Each run writes a journal under the app's data folder, which lets Undo put
/// every file back exactly where it came from.
/// </summary>
public static class FontOrganizer
{
    private const int MaxFolderLength = 60;

    /// <summary>
    /// Words that name a cut rather than a typeface, so a family ending in one is the same family
    /// without it. Deliberately narrow: "Sans", "Serif" and "Mono" mark different designs, not
    /// weights, and a number like the "2" of "Bardia 2" can be part of the name.
    /// </summary>
    private static readonly string[] WeightWords =
    {
        "thin", "extrathin", "ultrathin", "hairline", "extralight", "ultralight", "light",
        "semilight", "demilight", "book", "regular", "normal", "roman", "medium", "semibold",
        "demibold", "bold", "extrabold", "ultrabold", "heavy", "black", "extraheavy",
        "extra", "ultra", "super", "italic", "oblique", "upright", "italicbold", "bolditalic",
        "condensed", "narrow", "wide", "extended", "rounded",
    };

    public static string JournalPath => Path.Combine(AppSettings.DataRoot, "organize-journal.json");

    /// <summary>True for the Windows font store, whose files must stay where the system expects them.</summary>
    public static bool IsSystemFontFolder(string folder)
    {
        string system = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        return PathsEqual(folder, system);
    }

    private static bool PathsEqual(string a, string b) =>
        string.Equals(a.TrimEnd('\\', '/'), b.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The family a name stands for once the cut is dropped: "AbdoLine-Heavy" and "AbdoLine-Light"
    /// are one typeface, and "Bardia Bold" (a legacy name table that folds the weight into the
    /// family) is the same "Bardia" that declares itself "Bold" elsewhere.
    /// </summary>
    public static string BaseFamily(string name)
    {
        string[] parts = name.Replace('-', ' ').Replace('_', ' ')
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        // Never strip down to nothing: a family actually called "Regular" keeps its name.
        while (parts.Length > 1 && IsWeight(parts[^1]))
            parts = parts[..^1];
        return parts.Length == 0 ? "" : string.Join(' ', parts).Trim();
    }

    private static bool IsWeight(string word)
    {
        string w = word.Trim('.', ',', ')').ToLowerInvariant();
        return w.Length > 0 && Array.IndexOf(WeightWords, w) >= 0;
    }

    /// <summary>
    /// Files sitting directly in <paramref name="folder"/>, grouped by family. Groups smaller than
    /// <paramref name="minFiles"/> stay where they are, which is how the "big families only" option
    /// leaves a lone Regular file alone.
    /// </summary>
    public static OrganizePlan BuildPlan(string folder, IEnumerable<FontItem> items, int minFiles = 1)
    {
        // One file can hold several families; it follows its first one.
        var firstFamily = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (FontItem item in items)
            if (!firstFamily.ContainsKey(item.FilePath)) firstFamily[item.FilePath] = item.FamilyName;

        // Folders merge case-insensitively: "Bardia" and "bardia" are the same family on disk.
        var byFolder = new Dictionary<string, OrganizeGroup>(StringComparer.OrdinalIgnoreCase);
        var ordered = new List<OrganizeGroup>();
        foreach (var (path, family) in firstFamily)
        {
            if (!PathsEqual(Path.GetDirectoryName(path) ?? "", folder)) continue;
            string baseFamily = BaseFamily(family);
            if (baseFamily.Length == 0) continue;
            string folderName = SafeFolderName(baseFamily);
            if (!byFolder.TryGetValue(folderName, out OrganizeGroup? group))
            {
                byFolder[folderName] = group = new OrganizeGroup
                {
                    Family = baseFamily,
                    FolderName = folderName,
                    Paths = new List<string>(),
                };
                ordered.Add(group);
            }
            group.Paths.Add(path);
        }

        ordered.RemoveAll(g => g.Paths.Count < Math.Max(1, minFiles));
        return FinishPlan(folder, ordered);
    }

    /// <summary>
    /// Folders the chosen folder already holds, grouped by the family their own names stand for.
    /// An earlier run (or a download that unpacked one folder per weight) leaves "AbdoLine-Heavy"
    /// and "AbdoLine-Light" side by side; both reduce to "AbdoLine", so their files belong together.
    /// A folder whose name is not a family at all is left alone, and the folder that already carries
    /// the plain family name keeps its own files untouched.
    /// </summary>
    public static OrganizePlan BuildMergePlan(string folder, int minFiles = 1)
    {
        var byFamily = new Dictionary<string, OrganizeGroup>(StringComparer.OrdinalIgnoreCase);
        var ordered = new List<OrganizeGroup>();
        string[] subfolders;
        try
        {
            subfolders = Directory.GetDirectories(folder);
        }
        catch
        {
            return new OrganizePlan { SourceFolder = folder, Groups = ordered };
        }

        foreach (string dir in subfolders)
        {
            string name = Path.GetFileName(dir);
            string baseFamily = BaseFamily(name);
            // One folder per family is already the wanted shape: nothing to merge.
            if (baseFamily.Length == 0 || PathsEqual(SafeFolderName(baseFamily), name)) continue;

            string folderName = SafeFolderName(baseFamily);
            if (!byFamily.TryGetValue(folderName, out OrganizeGroup? group))
            {
                group = new OrganizeGroup
                {
                    Family = baseFamily,
                    FolderName = folderName,
                    Paths = new List<string>(),
                    SourceFolders = new List<string>(),
                };
                byFamily[folderName] = group;
                ordered.Add(group);
            }
            group.SourceFolders.Add(dir);
            group.Paths.AddRange(FontFiles(dir));
        }

        // A family needs the two folders it is split across to be worth the trip.
        ordered.RemoveAll(g => CountAll(g, folder) < Math.Max(1, minFiles));
        return FinishPlan(folder, ordered);
    }

    private static List<string> FontFiles(string dir)
    {
        var paths = new List<string>();
        try
        {
            paths.AddRange(Directory.GetFiles(dir).Where(FontCatalog.IsFontFile));
        }
        catch { }
        paths.Sort(StringComparer.OrdinalIgnoreCase);
        return paths;
    }

    /// <summary>Files the group would move, plus the ones already in the folder it keeps its name.</summary>
    private static int CountAll(OrganizeGroup group, string folder)
    {
        int count = group.Paths.Count;
        try { count += FontFiles(Path.Combine(folder, group.FolderName)).Count; }
        catch { }
        return count;
    }

    private static OrganizePlan FinishPlan(string folder, List<OrganizeGroup> ordered)
    {
        foreach (OrganizeGroup group in ordered)
            group.Paths.Sort(StringComparer.OrdinalIgnoreCase);
        ordered.Sort((a, b) => string.Compare(a.Family, b.Family, StringComparison.OrdinalIgnoreCase));
        return new OrganizePlan { SourceFolder = folder, Groups = ordered };
    }

    /// <summary>Turns a family name into a legal folder name, keeping names Windows reserves out of the way.</summary>
    public static string SafeFolderName(string family)
    {
        char[] chars = family.Trim().ToCharArray();
        var invalid = Path.GetInvalidFileNameChars();
        for (int i = 0; i < chars.Length; i++)
            if (Array.IndexOf(invalid, chars[i]) >= 0) chars[i] = '-';

        string name = new string(chars).TrimEnd(' ', '.');
        if (name.Length > MaxFolderLength) name = name[..MaxFolderLength].TrimEnd(' ', '.');
        if (name.Length == 0) name = "Other";
        return IsReserved(name) ? "_" + name : name;
    }

    private static bool IsReserved(string name)
    {
        string s = name.ToUpperInvariant();
        if (s is "CON" or "PRN" or "AUX" or "NUL" or "CLOCK$") return true;
        return s.Length == 4 && (s.StartsWith("COM") || s.StartsWith("LPT")) && char.IsDigit(s[3]);
    }

    /// <summary>Moves the planned files and journals every move that actually happened.</summary>
    public static (int Moved, List<string> Errors) Execute(OrganizePlan plan)
    {
        var done = new List<MoveRecord>();
        var errors = new List<string>();
        foreach (OrganizeGroup group in plan.Groups)
        {
            string dir = Path.Combine(plan.SourceFolder, group.FolderName);
            try
            {
                Directory.CreateDirectory(dir);
            }
            catch (Exception ex)
            {
                errors.Add($"{dir}: {ex.Message}");
                continue;
            }

            foreach (string source in group.Paths)
            {
                if (!File.Exists(source)) continue;
                string target = FreePath(Path.Combine(dir, Path.GetFileName(source)));
                try
                {
                    File.Move(source, target);
                    done.Add(new MoveRecord(source, target));
                }
                catch (Exception ex)
                {
                    errors.Add($"{Path.GetFileName(source)}: {ex.Message}");
                }
            }

            // A weight folder the merge emptied has nothing left to say for itself.
            foreach (string emptied in group.SourceFolders)
            {
                if (!PathsEqual(emptied, dir)) DeleteIfEmpty(emptied);
            }
        }

        if (done.Count > 0) WriteJournal(plan.SourceFolder, done);
        return (done.Count, errors);
    }

    private static string FreePath(string target)
    {
        if (!File.Exists(target)) return target;
        string dir = Path.GetDirectoryName(target)!;
        string stem = Path.GetFileNameWithoutExtension(target);
        string ext = Path.GetExtension(target);
        for (int n = 2; n < 1000; n++)
        {
            string candidate = Path.Combine(dir, $"{stem} ({n}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }
        return target;
    }

    private static void DeleteIfEmpty(string dir)
    {
        try
        {
            if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                Directory.Delete(dir);
        }
        catch { }
    }

    public static List<MoveRecord> ReadJournal(out string folder)
    {
        folder = "";
        try
        {
            if (!File.Exists(JournalPath)) return new List<MoveRecord>();
            var journal = JsonSerializer.Deserialize<OrganizeJournal>(File.ReadAllText(JournalPath));
            if (journal == null || journal.Moves.Count == 0) return new List<MoveRecord>();
            folder = journal.Folder;
            return journal.Moves;
        }
        catch
        {
            return new List<MoveRecord>();
        }
    }

    private static void WriteJournal(string folder, List<MoveRecord> done)
    {
        try
        {
            Directory.CreateDirectory(AppSettings.DataRoot);
            File.WriteAllText(JournalPath, JsonSerializer.Serialize(
                new OrganizeJournal { Folder = folder, Moves = done },
                new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    /// <summary>
    /// Walks the last organize back, newest move first, and drops the family folders it emptied.
    /// A file the user moved or deleted since then is skipped rather than recreated.
    /// </summary>
    public static (int Restored, List<string> Errors) Undo(List<MoveRecord> journal)
    {
        var errors = new List<string>();
        var emptied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int restored = 0;
        for (int i = journal.Count - 1; i >= 0; i--)
        {
            MoveRecord move = journal[i];
            if (!File.Exists(move.To) || File.Exists(move.From)) continue;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(move.From)!);
                File.Move(move.To, move.From);
                emptied.Add(Path.GetDirectoryName(move.To)!);
                restored++;
            }
            catch (Exception ex)
            {
                errors.Add($"{Path.GetFileName(move.To)}: {ex.Message}");
            }
        }

        foreach (string dir in emptied) DeleteIfEmpty(dir);

        if (restored > 0) DeleteJournalIfDrained(journal, restored);
        return (restored, errors);
    }

    private static void DeleteJournalIfDrained(List<MoveRecord> journal, int restored)
    {
        if (restored < journal.Count) return;
        try { File.Delete(JournalPath); } catch { }
    }
}
