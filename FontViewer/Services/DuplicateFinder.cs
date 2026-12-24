using FontViewer.Models;

namespace FontViewer.Services;

/// <summary>Two or more files that carry the very same family and cut.</summary>
public sealed class DupGroup
{
    public required string Title { get; init; }
    public required List<DupMember> Members { get; init; }
    public string CountText => $"{Members.Count} copies";
}

/// <summary>
/// Finds files that declare the same family and style, so a folder that grew copies over the years
/// can be thinned out. The copy that stays is the shortest, then first alphabetical path, which
/// normally means the one already living in the tidiest folder.
/// </summary>
public static class DuplicateFinder
{
    public static List<DupGroup> Find(IEnumerable<FontItem> items)
    {
        var seenFile = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var byKey = new Dictionary<string, List<DupMember>>(StringComparer.Ordinal);
        foreach (FontItem item in items)
        {
            // Two faces of one file share a path, so the file must be counted once.
            if (!seenFile.Add(item.FilePath)) continue;
            if (!byKey.TryGetValue(item.DupKey, out List<DupMember>? members))
                byKey[item.DupKey] = members = new List<DupMember>();
            members.Add(new DupMember(item));
        }

        var groups = new List<DupGroup>();
        foreach (List<DupMember> members in byKey.Values)
        {
            if (members.Count < 2) continue;
            members.Sort((a, b) => Compare(a.Item, b.Item));
            members[0].IsKeeper = true;
            for (int i = 1; i < members.Count; i++) members[i].Marked = true;
            FontItem first = members[0].Item;
            groups.Add(new DupGroup
            {
                Title = $"{first.FamilyName} — {first.Style}",
                Members = members,
            });
        }
        groups.Sort((a, b) => string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase));
        return groups;
    }

    private static int Compare(FontItem a, FontItem b)
    {
        int byLength = a.FilePath.Length.CompareTo(b.FilePath.Length);
        return byLength != 0 ? byLength
            : string.Compare(a.FilePath, b.FilePath, StringComparison.OrdinalIgnoreCase);
    }
}
