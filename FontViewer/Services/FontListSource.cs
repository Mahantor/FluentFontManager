using System.Collections.ObjectModel;
using System.Threading.Tasks;
using FontViewer.Models;
using Microsoft.UI.Xaml.Data;
using Windows.Foundation;

namespace FontViewer.Services;

/// <summary>
/// Virtualizing data source for one font folder.
///
/// Two independent throttles keep huge collections responsive:
///  1. The background scanner feeds matches in batches; the UI never receives
///     more than a flush worth of items at once.
///  2. ISupportIncrementalLoading hands the ListView only 10 real items per
///     page, and a preview bitmap is painted only once its container is
///     actually realized on screen.
/// </summary>
public sealed class FontListSource : ObservableCollection<FontItem>, ISupportIncrementalLoading
{
    public const int BatchSize = 10;

    private readonly List<FontItem> _master = new();
    private readonly List<FontItem> _filtered = new();
    private readonly object _gate = new();
    private TaskCompletionSource _dataSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private string _filter = "";
    private int _loaded;
    private bool _scanComplete;

    public int TotalScanned { get { lock (_gate) return _master.Count; } }
    public int MatchCount { get { lock (_gate) return _filtered.Count; } }

    public event Action? CountsChanged;

    public bool HasMoreItems
    {
        get { lock (_gate) return _loaded < _filtered.Count || !_scanComplete; }
    }

    public IAsyncOperation<LoadMoreItemsResult> LoadMoreItemsAsync(uint count) =>
        LoadBatchAsync().AsAsyncOperation();

    private async Task<LoadMoreItemsResult> LoadBatchAsync()
    {
        int added = 0;
        var batch = new List<FontItem>();
        while (added < BatchSize)
        {
            FontItem? next = null;
            lock (_gate)
            {
                if (_loaded < _filtered.Count) next = _filtered[_loaded++];
            }
            if (next != null)
            {
                batch.Add(next);
                added++;
                continue;
            }
            if (Volatile.Read(ref _scanComplete)) break;
            await WaitForDataAsync();
        }
        foreach (var item in batch) Add(item);
        CountsChanged?.Invoke();
        return new LoadMoreItemsResult { Count = (uint)added };
    }

    private async Task WaitForDataAsync()
    {
        var tcs = _dataSignal;
        var finished = await Task.WhenAny(tcs.Task, Task.Delay(250));
        if (finished == tcs.Task)
        {
            // If it was replaced while awaiting, keep waiting on the new one.
            if (!Volatile.Read(ref _scanComplete) && ReferenceEquals(_dataSignal, tcs))
                _dataSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    /// <summary>Called from the background scanner with a batch of freshly parsed fonts.</summary>
    public void AppendBatch(List<FontItem> items)
    {
        bool matchesAny = false;
        lock (_gate)
        {
            foreach (var item in items)
            {
                _master.Add(item);
                if (Matches(item))
                {
                    _filtered.Add(item);
                    matchesAny = true;
                }
            }
        }
        if (matchesAny) Signal();
        CountsChanged?.Invoke();
    }

    /// <summary>Called once when the scan finished: sorts everything and refreshes the view.</summary>
    public void CompleteScan()
    {
        lock (_gate)
        {
            _master.Sort((a, b) => string.Compare(a.FamilyName, b.FamilyName, StringComparison.OrdinalIgnoreCase));
            RebuildFilteredLocked();
            Volatile.Write(ref _scanComplete, true);
        }
        Signal();
        CountsChanged?.Invoke();
    }

    public void ApplyFilter(string text)
    {
        lock (_gate)
        {
            if (string.Equals(_filter, text, StringComparison.Ordinal)) return;
            _filter = text;
            RebuildFilteredLocked();
        }
        ResetVisible();
        Signal();
        CountsChanged?.Invoke();
    }

    /// <summary>
    /// Empties the list and reopens it for a fresh scan, keeping the filter the search box holds.
    /// Caller runs on UI thread.
    /// </summary>
    public void Reset()
    {
        lock (_gate)
        {
            _master.Clear();
            _filtered.Clear();
            _loaded = 0;
            Volatile.Write(ref _scanComplete, false);
            _dataSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        Clear();
        CountsChanged?.Invoke();
    }

    /// <summary>
    /// Drops the given files from the list where they stand, so the scroll position survives, and
    /// reports the card plus the index each one occupied for Undo to put back. Caller runs on UI thread.
    /// </summary>
    public List<(FontItem Item, int Index)> RemoveFiles(IEnumerable<string> deletedPaths)
    {
        var paths = new HashSet<string>(deletedPaths, StringComparer.OrdinalIgnoreCase);
        lock (_gate)
        {
            _master.RemoveAll(i => paths.Contains(i.FilePath));
            RebuildFilteredLocked();
        }
        var removed = new List<(FontItem, int)>();
        for (int i = Count - 1; i >= 0; i--)
        {
            if (!paths.Contains(this[i].FilePath)) continue;
            removed.Add((this[i], i));
            RemoveAt(i);
        }
        removed.Reverse();
        lock (_gate) _loaded = Math.Max(0, _loaded - removed.Count);
        CountsChanged?.Invoke();
        return removed;
    }

    /// <summary>Puts cards back at the index they were taken from. Caller runs on UI thread.</summary>
    public void RestoreFiles(IReadOnlyList<(FontItem Item, int Index)> removed)
    {
        if (removed.Count == 0) return;
        lock (_gate)
        {
            foreach (var (item, _) in removed)
                if (!_master.Contains(item)) _master.Add(item);
            _master.Sort((a, b) => string.Compare(a.FamilyName, b.FamilyName, StringComparison.OrdinalIgnoreCase));
            RebuildFilteredLocked();
            _loaded += removed.Count;
        }
        foreach (var (item, index) in removed)
            Insert(Math.Min(index, Count), item);
        CountsChanged?.Invoke();
    }

    private bool Matches(FontItem item) =>
        _filter.Length == 0 || item.FamilyName.Contains(_filter, StringComparison.OrdinalIgnoreCase);

    private void RebuildFilteredLocked()
    {
        _filtered.Clear();
        foreach (var item in _master)
            if (Matches(item)) _filtered.Add(item);
    }

    /// <summary>Re-seeds the visible ObservableCollection from the current filter state.</summary>
    private void ResetVisible()
    {
        Clear();
        _loaded = 0;
        var batch = new List<FontItem>();
        lock (_gate)
        {
            while (_loaded < _filtered.Count && _loaded < BatchSize)
            {
                batch.Add(_filtered[_loaded]);
                _loaded++;
            }
        }
        foreach (var item in batch) Add(item);
    }

    private void Signal()
    {
        var tcs = _dataSignal;
        _dataSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        tcs.TrySetResult();
    }
}
