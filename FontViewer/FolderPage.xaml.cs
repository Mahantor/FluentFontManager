using FontViewer.Models;
using FontViewer.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace FontViewer;

public sealed partial class FolderPage : UserControl, ITabContent
{
    private readonly string _folderPath;
    private readonly FontListSource _source = new();
    private readonly PreviewRenderer _renderer = PreviewRenderer.Instance;
    private readonly List<UndoBatch> _undoStack = new();
    private CancellationTokenSource? _scanCts;
    private DispatcherQueueTimer? _searchTimer;
    private DispatcherQueueTimer? _settingsTimer;
    private DispatcherQueueTimer? _reportTimer;
    private bool _scanStarted;
    private bool _renderQueued;

    /// <summary>One delete: where the files went in the Recycle Bin, and the cards they came from.</summary>
    private sealed record UndoBatch(List<string> Paths, List<(FontItem Item, int Index)> Cards);

    public FolderPage(string folderPath)
    {
        InitializeComponent();
        _folderPath = folderPath;
        Resources["Settings"] = PreviewSettings.Instance;
        List.ItemsSource = _source;
        _source.CountsChanged += UpdateCounts;
        PreviewSettings.Instance.PropertyChanged += Settings_PropertyChanged;
        Loaded += (_, _) =>
        {
            _renderer.SetScale(XamlRoot?.RasterizationScale ?? 1f);
            RequestRender();
        };
    }

    public string FolderPath => _folderPath;

    public FrameworkElement View => this;

    /// <summary>
    /// Starts over from an empty list and scans again. Used after the duplicate or organize commands
    /// moved files, which leaves the current cards pointing at paths that no longer exist.
    /// </summary>
    public void Rescan()
    {
        _scanCts?.Cancel();
        _source.Reset();
        _scanCts = new CancellationTokenSource();
        ScanRing.IsActive = true;
        StatusText.Text = "Scanning folder...";
        _ = ScanAsync();
    }

    /// <summary>Drops cards for files another page already deleted, without offering Undo for them.</summary>
    public void ForgetFiles(IReadOnlyList<string> paths)
    {
        if (_source.RemoveFiles(paths).Count == 0) return;
        UpdateCounts();
        RequestRender();
    }

    public IReadOnlyList<FontItem> SelectedItems =>
        List.SelectedItems.OfType<FontItem>().ToList();

    public event Action? SelectionChangedToWindow;
    public event Action? UndoStateChanged;

    public bool CanUndo => _undoStack.Count > 0;

    /// <summary>How many files the most recent delete would put back.</summary>
    public int UndoSize => _undoStack.Count > 0 ? _undoStack[^1].Paths.Count : 0;

    /// <summary>Starts the background scan the first time the tab is shown.</summary>
    public void Activate()
    {
        if (_scanStarted) return;
        _scanStarted = true;
        _scanCts = new CancellationTokenSource();
        _ = ScanAsync();
    }

    private async Task ScanAsync()
    {
        await FontScanner.ScanAsync(_folderPath, _source, _scanCts!.Token);
        ScanRing.IsActive = false;
        StatusText.Text = "Ready";
    }
    private void UpdateCounts()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            int match = _source.MatchCount;
            int total = _source.TotalScanned;
            CountText.Text = match == total ? $"{total:n0} fonts" : $"{match:n0} / {total:n0}";
        });
    }

    // ---------- preview rendering ----------

    private void List_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
        => RequestRender();

    private void List_SizeChanged(object sender, SizeChangedEventArgs e) => RequestRender();

    /// <summary>Coalesces render requests into one pass over the realized containers.</summary>
    private void RequestRender()
    {
        if (_renderQueued) return;
        _renderQueued = true;
        List.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Normal, () =>
        {
            _renderQueued = false;
            RenderRealized();
        });
    }

    private void RenderRealized()
    {
        int count = _source.Count;
        for (int i = 0; i < count; i++)
        {
            if (List.ContainerFromIndex(i) is not ListViewItem container) continue;
            if (container.Content is not FontItem item) continue;
            ApplyPreview(container, item);
        }
    }

    private void ApplyPreview(ListViewItem container, FontItem item)
    {
        double width = container.ActualWidth > 60 ? container.ActualWidth : List.ActualWidth - 16;
        if (width < 60) return;

        PreviewRenderer.Result? result = _renderer.Render(item, PreviewSettings.Instance, width);
        if (result == null) return;

        if (FindImage(container) is not Image image) return;
        image.Source = result.Bitmap;
        image.Width = result.WidthDip;
        image.Height = result.HeightDip;
    }

    private static Image? FindImage(DependencyObject root)
    {
        int children = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < children; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is Image image) return image;
            if (FindImage(child) is Image nested) return nested;
        }
        return null;
    }

    private void Settings_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        // The slider fires continuously; one pass per interaction is enough.
        _settingsTimer ??= DispatcherQueue.CreateTimer();
        _settingsTimer.Interval = TimeSpan.FromMilliseconds(70);
        _settingsTimer.IsRepeating = false;
        _settingsTimer.Stop();
        _settingsTimer.Tick -= OnSettingsTick;
        _settingsTimer.Tick += OnSettingsTick;
        _settingsTimer.Start();
    }

    private void OnSettingsTick(DispatcherQueueTimer sender, object args)
    {
        _renderer.Invalidate();
        RenderRealized();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        ClearSearchBtn.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Collapsed : Visibility.Visible;
        _searchTimer ??= DispatcherQueue.CreateTimer();
        _searchTimer.Interval = TimeSpan.FromMilliseconds(200);
        _searchTimer.IsRepeating = false;
        _searchTimer.Stop();
        _searchTimer.Tick -= OnSearchTick;
        _searchTimer.Tick += OnSearchTick;
        _searchTimer.Start();
    }

    private void OnSearchTick(DispatcherQueueTimer sender, object args)
    {
        _source.ApplyFilter(SearchBox.Text.Trim());
    }

    private void ClearSearch_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Text = "";
    }

    private void List_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        SelectionChangedToWindow?.Invoke();
    }

    private async void DeleteOne_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: FontItem item })
            await DeleteItemsAsync(new[] { item });
    }

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        // The renderer caches bitmaps per file, so a folder that changed on disk needs them dropped.
        _renderer.Invalidate();
        Rescan();
    }

    private static FontItem? Card(object sender) =>
        sender is FrameworkElement { Tag: FontItem item } ? item : null;

    private async void OpenLocation_Click(object sender, RoutedEventArgs e)
    {
        if (Card(sender) is not FontItem item) return;
        string? error = FontActions.OpenLocation(item.FilePath);
        if (error != null) await ShowErrorAsync("Open font location", error);
    }

    private void CopyOne_Click(object sender, RoutedEventArgs e)
    {
        if (Card(sender) is not FontItem item) return;
        string? error = FontActions.CopyToClipboard(new[] { item.FilePath });
        Report(error == null ? $"{item.FileName} is on the clipboard." : error, error != null);
    }

    private async void InstallOne_Click(object sender, RoutedEventArgs e)
    {
        if (Card(sender) is not FontItem item) return;
        // The shell command and the check that follows it both take a moment, and the card list must
        // keep painting while they run.
        var (asked, error) = await Task.Run(() => FontActions.Install(new[] { item.FilePath }));
        if (error != null) await ShowErrorAsync("Install font", error);
        else Report($"{item.FileName} is installed for your Windows account.", false);
    }

    /// <summary>Leaves a line in the status bar for a few seconds, then hands it back to the scanner.</summary>
    private void Report(string message, bool isError)
    {
        StatusText.Text = message;
        StatusText.Opacity = isError ? 1 : 0.7;
        _reportTimer ??= DispatcherQueue.CreateTimer();
        _reportTimer.Interval = TimeSpan.FromSeconds(4);
        _reportTimer.IsRepeating = false;
        _reportTimer.Stop();
        _reportTimer.Tick -= OnReportTick;
        _reportTimer.Tick += OnReportTick;
        _reportTimer.Start();
    }

    private void OnReportTick(DispatcherQueueTimer sender, object args)
    {
        StatusText.Text = _scanCts is { IsCancellationRequested: false } && ScanRing.IsActive
            ? "Scanning folder..."
            : "Ready";
        StatusText.Opacity = 0.7;
    }

    /// <summary>The list has keyboard focus (arrow keys walk the cards), so Delete acts on it.</summary>
    private async void List_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Delete) return;
        var items = SelectedItems;
        if (items.Count == 0) return;
        e.Handled = true;
        await DeleteItemsAsync(items);
    }

    public Task DeleteSelectedAsync() => DeleteItemsAsync(SelectedItems);

    private async Task DeleteItemsAsync(IReadOnlyList<FontItem> items)
    {
        if (items.Count == 0) return;
        var paths = items.Select(i => i.FilePath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        // The warning is optional (the "Ask before delete" box); errors still surface either way.
        if (!AppSettings.Current.SkipDeleteConfirm)
        {
            var confirm = new ContentDialog
            {
                XamlRoot = this.XamlRoot,
                Title = "Delete fonts",
                Content = $"{items.Count} font(s) from {paths.Count} file(s) will be moved to the "
                        + "Windows Recycle Bin.\nThe Undo button restores them from there.\n\nContinue?",
                PrimaryButtonText = "Delete",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
            };
            if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
        }

        // The shell talks to Explorer and may show a warning of its own, so keep it off the UI thread.
        var (error, deleted) = await Task.Run(() => FontDisposer.DeleteToRecycleBin(paths));
        if (error != null)
        {
            await ShowErrorAsync("Delete failed", error);
            return;
        }
        if (deleted.Count == 0) return;

        var cards = _source.RemoveFiles(deleted);
        _undoStack.Add(new UndoBatch(deleted, cards));
        List.SelectedItems.Clear();
        UpdateCounts();
        FocusCard(cards.Count > 0 ? cards[0].Index : 0);
        UndoStateChanged?.Invoke();
    }

    /// <summary>Puts the last delete back and selects the first card that returns.</summary>
    public async Task UndoLastAsync()
    {
        if (_undoStack.Count == 0) return;
        UndoBatch batch = _undoStack[^1];
        _undoStack.RemoveAt(_undoStack.Count - 1);

        var (_, error) = await Task.Run(() => FontDisposer.RestoreFromRecycleBin(batch.Paths));

        // A file the bin could not hand back must not come back as a card.
        var back = batch.Cards.Where(c => File.Exists(c.Item.FilePath)).ToList();
        _source.RestoreFiles(back);
        UpdateCounts();
        UndoStateChanged?.Invoke();

        if (back.Count > 0) FocusCard(back[0].Index);
        if (error != null) await ShowErrorAsync("Undo incomplete", error);
    }

    /// <summary>Selects a card and hands the keyboard to the list, so arrows and Delete keep working.</summary>
    private void FocusCard(int index)
    {
        int target = Math.Min(index, _source.Count - 1);
        if (target < 0) return;
        List.SelectedIndex = target;
        List.ScrollIntoView(List.SelectedItem);
        List.Focus(FocusState.Programmatic);
    }

    private async Task ShowErrorAsync(string title, string message)
    {
        var err = new ContentDialog
        {
            XamlRoot = this.XamlRoot,
            Title = title,
            Content = message,
            CloseButtonText = "OK",
        };
        await err.ShowAsync();
    }

    public void CancelScan() => _scanCts?.Cancel();

    /// <summary>Tab is closing: stop the background scan.</summary>
    public void Cleanup()
    {
        CancelScan();
        PreviewSettings.Instance.PropertyChanged -= Settings_PropertyChanged;
        _settingsTimer?.Stop();
    }
}
