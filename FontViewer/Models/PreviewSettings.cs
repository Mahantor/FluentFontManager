using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Colors = Microsoft.UI.Colors;

namespace FontViewer.Models;

/// <summary>
/// Shared preview options. All tabs bind to the same instance, mirroring the
/// original FontViewer where one toolbar drives the whole font list.
/// PreviewRenderer reads these values directly when it draws a card's bitmap,
/// so every property must raise PropertyChanged.
/// </summary>
public sealed class PreviewSettings : INotifyPropertyChanged
{
    public static PreviewSettings Instance { get; } = new();

    private string _sampleText = "The quick brown fox jumps over the lazy dog.";
    private double _fontSize = 16;
    private bool _bold, _italic, _underline, _strikeout;
    private Color _textColor = Colors.Black;
    private Color _backColor = Colors.White;
    private SolidColorBrush? _textBrush, _backBrush;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string SampleText
    {
        get => _sampleText;
        set { if (_sampleText != value) { _sampleText = value; Raise(); } }
    }

    public double FontSize
    {
        get => _fontSize;
        set { if (_fontSize != value) { _fontSize = value; Raise(); } }
    }

    public bool Bold
    {
        get => _bold;
        set { if (_bold != value) { _bold = value; Raise(); } }
    }

    public bool Italic
    {
        get => _italic;
        set { if (_italic != value) { _italic = value; Raise(); } }
    }

    public bool Underline
    {
        get => _underline;
        set { if (_underline != value) { _underline = value; Raise(); } }
    }

    public bool Strikeout
    {
        get => _strikeout;
        set { if (_strikeout != value) { _strikeout = value; Raise(); } }
    }

    public Color TextColor
    {
        get => _textColor;
        set { if (_textColor.Equals(value)) return; _textColor = value; _textBrush = null; Raise(); Raise(nameof(TextBrush)); }
    }

    public Color BackColor
    {
        get => _backColor;
        set { if (_backColor.Equals(value)) return; _backColor = value; _backBrush = null; Raise(); Raise(nameof(BackBrush)); }
    }

    /// <summary>Only used by the toolbar swatches; the preview text colour is applied by PreviewRenderer.</summary>
    public SolidColorBrush TextBrush => _textBrush ??= new SolidColorBrush(_textColor);
    public SolidColorBrush BackBrush => _backBrush ??= new SolidColorBrush(_backColor);

    public string ColorToHex(Color c) => $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";

    public static Color HexToColor(string hex)
    {
        try
        {
            hex = hex.TrimStart('#');
            if (hex.Length == 6) hex = "FF" + hex;
            return Color.FromArgb(
                Convert.ToByte(hex[0..2], 16),
                Convert.ToByte(hex[2..4], 16),
                Convert.ToByte(hex[4..6], 16),
                Convert.ToByte(hex[6..8], 16));
        }
        catch
        {
            return Colors.Black;
        }
    }

    void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
