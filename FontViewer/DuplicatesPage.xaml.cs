using System.Collections.ObjectModel;
using FontViewer.Models;
using FontViewer.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace FontViewer;

/// <summary>
/// Review page for files that carry the same family and cut. The copies of one family sit directly
/// behind each other, the ones picked for deletion wear a faint red halo, and Apply sends them to the
/// Windows Recycle Bin. Ticking a card moves it between the two sets, so the user decides which copy
/// survives.
/// </summary>
public sealed partial class DuplicatesPage : UserControl, ITabContent
{
    private readonly PreviewRenderer _renderer = PreviewRenderer.Instance;
    private readonly Func<Task<string?>> _pickFolder;
    private readonly List<FontItem> _items = new();
    private readonly ObservableCollection<DupMember> _rows = new();
    private readonly List<string> _lastDeleted = new();
    private DispatcherQueueTimer? _settingsTimer;
    private CancellationTokenSource? _scanCts;
    private string _folder = "";
    private bool _renderQueued;

    /// <summary>Paths the page removed from disk, so the folder tabs can drop the same cards.</summary>
    public event Action<IReadOnlyList<string>>? FilesDeleted;

    /// <summary>Raised after files came back from the Recycle Bin, so folder tabs can re-scan.</summary>
    public event Action<IReadOnlyList<string>>? FilesRestored;

    public DuplicatesPage(string? folder, Func<Task<string?>> pickFolder)
    {
        InitializeComponent();
        _pickFolder = pickFolder;
        List.ItemsSource = _rows;
        PreviewSettings.Instance.PropertyChanged += Settings_PropertyChanged;
        Loaded += (_, _) =>
        {
            _renderer.SetScale(XamlRoot?.RasterizationScale ?? 1f);
            RequestRender();
        };

        if (string.IsNullOrEmpty(folder)) SetStatus("Choose a folder to look for duplicate fonts.");
        else StartScan(folder);
    }

    public FrameworkElement View => this;

    /// <summary>The folder currently searched. Empty until one is chosen.</summary>
    public string FolderPath => _folder;

    public void Activate() { }

    public void Cleanup()
    {
        _scanCts?.Cancel();
        PreviewSettings.Instance.PropertyChanged -= Settings_PropertyChanged;
        _settingsTimer?.Stop();
    }

    private void StartScan(string folder)
    {
        _folder = folder;
        _scanCts?.Cancel();
        _scanCts = new CancellationTokenSource();
        ScanRing.IsActive = true;
        ApplyBtn.IsEnabled = false;
        SetStatus($"Scanning {folder} ...");
        _ = ScanAsync(_scanCts.Token);
    }

    private async Task ScanAsync(CancellationToken ct)
    {
        try
        {
            List<FontItem> found = await FontCatalog.CollectAsync(_folder, ct);
            _items.Clear();
            _items.AddRange(found);
            Rebuild();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { SetStatus($"Scan failed: {ex.Message}"); }
        finally { ScanRing.IsActive = false; }
    }

    /// <summary>Re-runs the duplicate search over whatever <see cref="_items"/> holds now.</summary>
    private void Rebuild()
    {
        foreach (DupMember row in _rows) row.PropertyChanged -= Member_PropertyChanged;
        _rows.Clear();

        List<DupGroup> found = DuplicateFinder.Find(_items);
        for (int g = 0; g < found.Count; g++)
        {
            DupGroup group = found[g];
            for (int i = 0; i < group.Members.Count; i++)
            {
                DupMember member = group.Members[i];
                member.ShowsHeader = i == 0;
                member.IsLastInGroup = i == group.Members.Count - 1;
                member.GroupHeader = i == 0
                    ? $"{g + 1} · {group.Title} · {group.CountText}"
                    : "";
                member.PropertyChanged += Member_PropertyChanged;
                _rows.Add(member);
            }
        }
        UpdateSummary();
        RequestRender();
    }

    private void Member_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DupMember.Marked)) UpdateSummary();
    }

    private void UpdateSummary()
    {
        int marked = _rows.Count(m => m.Marked);
        ApplyBtn.IsEnabled = marked > 0;
        ApplyText.Text = marked > 0 ? $"Apply ({marked})" : "Apply";
        RestoreBtn.Visibility = _lastDeleted.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RestoreText.Text = $"Restore ({_lastDeleted.Count})";

        if (_rows.Count == 0)
        {
            HeaderText.Text = "Duplicate fonts";
            if (_folder.Length > 0) SetStatus($"No duplicate fonts in {_folder}.");
            return;
        }

        int groups = _rows.Count(m => m.ShowsHeader);
        int wiped = WipedFamilies();
        HeaderText.Text = $"Duplicate fonts — {groups} famil{(groups == 1 ? "y" : "ies")}, {_rows.Count} copies";
        string warning = wiped > 0 ? $"  Warning: {wiped} would lose every copy." : "";
        SetStatus($"{marked} of {_rows.Count} copies are marked for deletion.{warning}");
    }

    /// <summary>Families where every remaining copy is marked, i.e. the family would disappear.</summary>
    private int WipedFamilies()
    {
        int wiped = 0;
        bool inGroup = false, allMarked = false;
        foreach (DupMember row in _rows)
        {
            // A header opens a block, so the block before it is complete and can be judged.
            if (row.ShowsHeader)
            {
                if (inGroup && allMarked) wiped++;
                inGroup = true;
                allMarked = row.Marked;
            }
            else
            {
                allMarked &= row.Marked;
            }
        }
        if (inGroup && allMarked) wiped++;
        return wiped;
    }

    private void SetStatus(string text) => StatusText.Text = text;

    // ---------- preview painting ----------

    private void List_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
        => RequestRender();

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
        for (int i = 0; i < _rows.Count; i++)
        {
            if (List.ContainerFromIndex(i) is not ListViewItem container) continue;
            if (container.Content is not DupMember member) continue;
            ApplyPreview(container, member);
        }
    }

    private void ApplyPreview(ListViewItem container, DupMember member)
    {
        if (FindImage(container) is not Image image) return;

        // The preview box, not the row: the group frame, the card margin, its halo border and the card
        // padding all sit between the two, and measuring the row made the bitmap wider than the card.
        double width = image.Parent is FrameworkElement host && host.ActualWidth > 60
            ? host.ActualWidth
            : container.ActualWidth - 60;
        if (width < 60) return;

        PreviewRenderer.Result? result = _renderer.Render(member.Item, PreviewSettings.Instance, width);
        if (result == null) return;
        if (image.Source == result.Bitmap && image.Width == result.WidthDip) return;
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

    // ---------- commands ----------

    private void ChooseFolder_Click(object sender, RoutedEventArgs e) => _ = ChooseFolderAsync();

    private async Task ChooseFolderAsync()
    {
        string? folder = await _pickFolder();
        if (folder != null) StartScan(folder);
    }

    private async void Apply_Click(object sender, RoutedEventArgs e) => await ApplyAsync();

    private async Task ApplyAsync()
    {
        var paths = _rows.Where(m => m.Marked)
            .Select(m => m.Item.FilePath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (paths.Count == 0) return;

        int wiped = WipedFamilies();
        var confirm = new ContentDialog
        {
            XamlRoot = this.XamlRoot,
            Title = "Delete duplicate fonts",
            Content = $"{paths.Count} file(s) will be moved to the Windows Recycle Bin."
                    + (wiped > 0 ? $"\n{wiped} famil{(wiped == 1 ? "y" : "ies")} would lose every copy." : "")
                    + "\nThe Restore button here puts them back.\n\nContinue?",
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;

        ApplyBtn.IsEnabled = false;
        var (error, deleted) = await Task.Run(() => FontDisposer.DeleteToRecycleBin(paths));
        if (error != null)
        {
            await ShowErrorAsync("Delete failed", error);
            UpdateSummary();
            return;
        }
        if (deleted.Count == 0)
        {
            UpdateSummary();
            return;
        }

        _lastDeleted.AddRange(deleted);
        var gone = new HashSet<string>(deleted, StringComparer.OrdinalIgnoreCase);
        _items.RemoveAll(i => gone.Contains(i.FilePath));
        Rebuild();
        FilesDeleted?.Invoke(deleted);
    }

    private async void Restore_Click(object sender, RoutedEventArgs e) => await RestoreAsync();

    private async Task RestoreAsync()
    {
        var waiting = _lastDeleted.ToList();
        _lastDeleted.Clear();
        var (_, error) = await Task.Run(() => FontDisposer.RestoreFromRecycleBin(waiting));

        var back = waiting.Where(File.Exists).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (back.Count > 0)
        {
            var known = _items.Select(i => i.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var restored = new List<FontItem>();
            foreach (string path in back)
                if (known.Add(path)) restored.AddRange(FontCatalog.ReadItems(path));
            _items.AddRange(restored);
            FontCatalog.SortByFamily(_items);
        }
        Rebuild();
        if (back.Count > 0) FilesRestored?.Invoke(back.ToList());
        if (error != null) await ShowErrorAsync("Restore incomplete", error);
    }

    private async Task ShowErrorAsync(string title, string message)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = this.XamlRoot,
            Title = title,
            Content = message,
            CloseButtonText = "OK",
        };
        await dialog.ShowAsync();
    }
}
