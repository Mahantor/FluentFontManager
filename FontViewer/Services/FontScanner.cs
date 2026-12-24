using FontViewer.Models;

namespace FontViewer.Services;

/// <summary>
/// Streams a folder's fonts into a paged source on a background thread. Never touches the UI thread
/// and never registers fonts with the system.
/// </summary>
public static class FontScanner
{
    /// <summary>
    /// Enumerates font files and parses family names on a background thread, pushing batches to the
    /// source. Subfolders are walked too, so files organized into per-family folders still appear.
    /// </summary>
    public static Task ScanAsync(string folder, FontListSource source, CancellationToken ct) => Task.Run(() =>
    {
        var batch = new List<FontItem>(200);
        foreach (string file in FontCatalog.EnumerateFontFiles(folder))
        {
            if (ct.IsCancellationRequested) break;
            foreach (FontItem item in FontCatalog.ReadItems(file))
            {
                batch.Add(item);
                if (batch.Count >= 200)
                {
                    source.AppendBatch(batch);
                    batch = new List<FontItem>(200);
                }
            }
        }

        // A cancelled scan must not hand its tail to the source: by now a refresh may have cleared
        // the list and started a newer scan that those items would leak into.
        if (ct.IsCancellationRequested) return;
        if (batch.Count > 0) source.AppendBatch(batch);
        source.CompleteScan();
    }, ct);
}
