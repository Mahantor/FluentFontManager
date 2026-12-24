using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace FontViewer.Models;

/// <summary>
/// One file inside a duplicate group. The check box and the faint red halo are the same state: marked
/// means Apply will send this copy to the Recycle Bin.
/// <para>
/// Each member also draws one segment of the blue rail that brackets its group on both sides. The rows
/// sit flush, so the segments join into bars as tall as the whole family; only the gap that opens a
/// new group breaks them, which is what tells the eye where one family ends.
/// </para>
/// </summary>
public sealed class DupMember : INotifyPropertyChanged
{
    private static readonly SolidColorBrush ClearBack = new();
    private static readonly SolidColorBrush MarkedBack = new(Windows.UI.Color.FromArgb(0x1A, 0xFF, 0x4D, 0x4D));
    // 13% gray reads as a hairline on both themes; the previous 8% vanished on the light card.
    private static readonly SolidColorBrush ClearEdge = new(Windows.UI.Color.FromArgb(0x22, 0x80, 0x80, 0x80));
    private static readonly SolidColorBrush MarkedEdge = new(Windows.UI.Color.FromArgb(0x99, 0xFF, 0x4D, 0x4D));

    private bool _marked;
    private string _groupHeader = "";
    private bool _showsHeader;
    private bool _isLast;

    public DupMember(FontItem item) => Item = item;

    public FontItem Item { get; }

    /// <summary>True for the copy the finder suggests keeping, shown as a badge next to its name.</summary>
    public bool IsKeeper { get; set; }

    public string GroupHeader
    {
        get => _groupHeader;
        set { _groupHeader = value; Changed(); Changed(nameof(HeaderVisibility)); }
    }

    /// <summary>First member of its group: draws the band and opens the gap above it.</summary>
    public bool ShowsHeader
    {
        get => _showsHeader;
        set
        {
            _showsHeader = value;
            Changed();
            Changed(nameof(HeaderVisibility));
            Changed(nameof(RowMargin));
        }
    }

    /// <summary>Last member of its group: rounds the bottom of the rail.</summary>
    public bool IsLastInGroup
    {
        get => _isLast;
        set { _isLast = value; Changed(); Changed(nameof(RailCorner)); }
    }

    /// <summary>The gap that opens a new group; copies inside one group stay flush so the rail joins up.</summary>
    public Thickness RowMargin => ShowsHeader ? new Thickness(0, 16, 0, 0) : new Thickness(0, 0, 0, 0);

    /// <summary>
    /// The rail runs only beside the cards, so its top is square and abuts the band without a seam; half
    /// its width is the largest radius that still reads as a round end rather than a pinched one.
    /// </summary>
    public CornerRadius RailCorner => IsLastInGroup ? new CornerRadius(0, 0, 2.5, 2.5) : new CornerRadius(0);

    public bool Marked
    {
        get => _marked;
        set
        {
            if (_marked == value) return;
            _marked = value;
            Changed();
            Changed(nameof(HaloBackground));
            Changed(nameof(HaloBorder));
        }
    }

    public string FamilyName => Item.FamilyName;
    public string Style => Item.Style;
    public string FileLine => $"{Item.FileName} · {Item.FileSizeText}";
    public string FolderPath => Path.GetDirectoryName(Item.FilePath) ?? "";
    public Visibility HeaderVisibility => ShowsHeader ? Visibility.Visible : Visibility.Collapsed;
    public Visibility KeeperVisibility => IsKeeper ? Visibility.Visible : Visibility.Collapsed;
    public SolidColorBrush HaloBackground => Marked ? MarkedBack : ClearBack;
    public SolidColorBrush HaloBorder => Marked ? MarkedEdge : ClearEdge;
    public event PropertyChangedEventHandler? PropertyChanged;

    private void Changed([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
