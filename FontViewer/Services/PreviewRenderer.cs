using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using FontViewer.Models;
using FontViewer.Preview;
using Microsoft.UI.Xaml.Media.Imaging;

namespace FontViewer.Services;

/// <summary>
/// Turns preview settings into bitmaps the ListView can show.
///
/// A preview cannot be a live TextBlock: XAML resolves families from a process-wide DirectWrite
/// snapshot taken when the process started, and on this Windows build the only in-process refresh
/// entry point (DWriteCreateFactory) returns E_NOINTERFACE, so a font that is not already
/// installed never resolves in a TextBlock. Each card is therefore painted by
/// <see cref="GdiTextPainter"/> straight from its own font file, with the same settings the
/// TextBlock used to bind to (size, bold/italic/underline/strikeout, colours, wrap, three-line cap).
///
/// Only containers that are on screen get painted, and results are cached per
/// (file, family, settings, pixel width). Bitmaps are rendered at device resolution and shown at
/// the matching logical size, so text stays crisp on every scale factor.
/// </summary>
public sealed class PreviewRenderer
{
    public sealed record Result(WriteableBitmap Bitmap, double WidthDip, double HeightDip);

    private const int MaxLines = 3;
    private const int CacheLimit = 160;
    private const int TemplatePaddingDip = 24;
    private const string UnloadableFamily = "Segoe UI";

    private static readonly PreviewRenderer Shared = new();
    public static PreviewRenderer Instance => Shared;

    private readonly Dictionary<string, Result> _cache = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _order = new();
    private readonly Dictionary<string, FontCmap?> _coverage = new(StringComparer.OrdinalIgnoreCase);

    private long _version;
    private double _scale = 1d;

    /// <summary>Drops every cached bitmap; forces a repaint after a setting changes.</summary>
    public void Invalidate()
    {
        _version++;
        _cache.Clear();
        _order.Clear();
    }

    public void SetScale(double scale)
    {
        if (scale <= 0 || Math.Abs(scale - _scale) < 0.001f) return;
        _scale = scale;
        Invalidate();
    }

    /// <summary>
    /// Returns the preview for <paramref name="item"/>. Files GDI+ cannot load at all are painted
    /// with <see cref="UnloadableFamily"/>, which is final, so it is cached like any other result.
    /// </summary>
    public Result? Render(FontItem item, PreviewSettings settings, double availableWidthDip)
    {
        int widthPx = Math.Max(32, (int)Math.Round((availableWidthDip - TemplatePaddingDip) * _scale));

        string key = string.Create(CultureInfo.InvariantCulture,
            $"{item.FilePath}|{item.FamilyName}|{_version}|{widthPx}");

        if (_cache.TryGetValue(key, out var cached))
        {
            if (_order.First?.Value != key)
            {
                _order.Remove(key);
                _order.AddFirst(key);
            }
            return cached;
        }

        var request = new PreviewRequest
        {
            FilePath = item.FilePath,
            FamilyHint = item.FamilyName,
            Coverage = CoverageFor(item.FilePath),
            FallbackFamily = UnloadableFamily,
            Text = settings.SampleText,
            EmPixels = (float)Math.Max(4, settings.FontSize * _scale),
            Style = ToStyle(settings),
            WidthPixels = widthPx,
            MaxLines = MaxLines,
            BackArgb = ToArgb(settings.BackColor),
            TextArgb = ToArgb(settings.TextColor),
            TopPaddingPixels = (int)Math.Round(Math.Max(4, settings.FontSize * 0.25) * _scale),
            BottomPaddingPixels = (int)Math.Round(Math.Max(6, settings.FontSize * 0.35) * _scale),
        };

        PreviewResult? painted = GdiTextPainter.Render(request);
        if (painted == null) return null;

        var result = new Result(ToWriteableBitmap(painted), painted.Width / _scale,
            painted.Height / _scale);
        _cache[key] = result;
        _order.AddFirst(key);
        while (_order.Count > CacheLimit)
        {
            var oldest = _order.Last;
            if (oldest == null) break;
            _order.RemoveLast();
            _cache.Remove(oldest.Value);
        }
        return result;
    }

    /// <summary>cmap tables are small and only visible files are ever painted.</summary>
    private FontCmap? CoverageFor(string path)
    {
        if (_coverage.Count > 200) _coverage.Clear();
        if (!_coverage.TryGetValue(path, out var cmap))
            _coverage[path] = cmap = FontCmap.TryOpen(path);
        return cmap;
    }

    private static PreviewStyle ToStyle(PreviewSettings s)
    {
        var style = PreviewStyle.None;
        if (s.Bold) style |= PreviewStyle.Bold;
        if (s.Italic) style |= PreviewStyle.Italic;
        if (s.Underline) style |= PreviewStyle.Underline;
        if (s.Strikeout) style |= PreviewStyle.Strikeout;
        return style;
    }

    private static uint ToArgb(Windows.UI.Color c) =>
        ((uint)c.A << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;

    private static WriteableBitmap ToWriteableBitmap(PreviewResult source)
    {
        var bitmap = new WriteableBitmap(source.Width, source.Height);
        source.Bgra.CopyTo(0, bitmap.PixelBuffer, 0u, source.Bgra.Length);
        bitmap.Invalidate();
        return bitmap;
    }
}
