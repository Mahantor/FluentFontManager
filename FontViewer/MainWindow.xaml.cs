using System.Text;
using FontViewer.Models;
using FontViewer.Services;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;
using WinRT;
using Colors = Microsoft.UI.Colors;

namespace FontViewer;

public sealed partial class MainWindow : Window
{
    private static readonly (string Tag, string Text)[] Pangrams =
    {
        ("ENG", "The quick brown fox jumps over the lazy dog."),
        ("RUS", "Съешь же ещё этих мягких французских булок, да выпей чаю."),
        ("FA", "شیر خورشید فرتوت قذاف را صبح جمعه با چشیدن طعم آن لذت برد."),
        ("1?*@", "1234567890.,!?@#$%&№`\"^<>*-—~+=:;({[]})\\|/"),
    };

    private readonly AppSettings _settings;
    private readonly Dictionary<string, TabViewItem> _tabs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<TabViewItem, ITabContent> _pages = new();
    private TabViewItem? _duplicatesTab;
    private MicaController? _mica;
    private SystemBackdropConfiguration _backdropConfig = new() { IsInputActive = true };
    private bool _syncingSize;

    public MainWindow()
    {
        InitializeComponent();
        _settings = AppSettings.Load();
        AppSettings.Current = _settings;

        var s = PreviewSettings.Instance;
        s.SampleText = _settings.SampleText;
        s.FontSize = _settings.FontSize;
        s.Bold = _settings.Bold;
        s.Italic = _settings.Italic;
        s.Underline = _settings.Underline;
        s.Strikeout = _settings.Strikeout;
        s.TextColor = PreviewSettings.HexToColor(_settings.TextColor);
        s.BackColor = PreviewSettings.HexToColor(_settings.BackColor);

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        TryEnableMica();
        ApplyTheme();

        ConfigureWindow();
        WireToolbar();

        Activated += OnActivated;
        Closed += OnClosed;
        Tabs.SelectionChanged += Tabs_SelectionChanged;
        Tabs.TabCloseRequested += Tabs_TabCloseRequested;

        foreach (var item in Pangrams)
            PangramBox.Items.Add(new ComboBoxItem { Content = item.Tag });

        foreach (string folder in _settings.FontFolders.ToList())
            AddTab(folder, select: false);
        if (Tabs.TabItems.Count > 0)
            Tabs.SelectedIndex = 0;
    }

    private void TryEnableMica()
    {
        if (!MicaController.IsSupported()) return;
        _mica = new MicaController();
        _mica.AddSystemBackdropTarget(this.As<ICompositionSupportsSystemBackdrop>());
        _mica.SetSystemBackdropConfiguration(_backdropConfig);
    }

    private void ConfigureWindow()
    {
        // Without this the taskbar and Alt+Tab show WinUI's placeholder, not the exe icon.
        string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "icon.ico");
        if (File.Exists(iconPath)) AppWindow.SetIcon(iconPath);

        // A width wider than the screen is not rejected outright, it is cut down to whatever still fits
        // to the right of the window's current left edge — and that edge is chosen by the shell, so the
        // same stored 2000 came out as 1940 once and 1189 another time. Pinning the corner to the work
        // area first makes the resulting size the same on every launch.
        DisplayArea area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest);
        AppWindow.Move(new Windows.Graphics.PointInt32(area.WorkArea.X, area.WorkArea.Y));
        AppWindow.Resize(new Windows.Graphics.SizeInt32(
            (int)_settings.WindowWidth, (int)_settings.WindowHeight));
        if (AppWindow.Presenter is OverlappedPresenter p && _settings.Maximized)
            p.Maximize();
    }

    private void WireToolbar()
    {
        SizeSlider.Value = PreviewSettings.Instance.FontSize;
        SizeBox.Value = PreviewSettings.Instance.FontSize;
        BoldTb.IsChecked = PreviewSettings.Instance.Bold;
        ItalicTb.IsChecked = PreviewSettings.Instance.Italic;
        UnderlineTb.IsChecked = PreviewSettings.Instance.Underline;
        StrikeTb.IsChecked = PreviewSettings.Instance.Strikeout;
        TextColorSwatch.Background = PreviewSettings.Instance.TextBrush;
        BackColorSwatch.Background = PreviewSettings.Instance.BackBrush;
        SampleBox.Text = PreviewSettings.Instance.SampleText;
        MenuTabNamesText.Text = _settings.ShortTabNames ? "Long tab names" : "Short tab names";
        AskBeforeDeleteCb.IsChecked = !_settings.SkipDeleteConfirm;
    }

    #region Tabs

    private FolderPage? CurrentPage =>
        Tabs.SelectedItem is TabViewItem t && _pages.TryGetValue(t, out ITabContent? page)
            ? page as FolderPage
            : null;

    /// <summary>
    /// Folder of whichever tab is open, including the ones that are not a folder listing. Null when
    /// the tab has no folder yet, so the caller knows to ask for one.
    /// </summary>
    private string? CurrentFolderPath
    {
        get
        {
            if (Tabs.SelectedItem is not TabViewItem t || !_pages.TryGetValue(t, out ITabContent? page))
                return null;
            string path = page.FolderPath;
            return path.Length == 0 ? null : path;
        }
    }

    private IEnumerable<FolderPage> FolderPages => _pages.Values.OfType<FolderPage>();

    private void AddTab(string path, bool select)
    {
        if (_tabs.TryGetValue(path, out var existing))
        {
            if (select) Tabs.SelectedItem = existing;
            return;
        }
        if (!Directory.Exists(path)) return;

        var page = new FolderPage(path);
        page.SelectionChangedToWindow += UpdateDeleteButton;
        page.UndoStateChanged += UpdateUndoButton;
        var tab = new TabViewItem
        {
            Header = TabHeader(path),
            Tag = path,
            IconSource = new FontIconSource { Glyph = "\uE8B7" },
        };
        AddTab(tab, page, select);
        _tabs[path] = tab;

        if (!_settings.FontFolders.Contains(path, StringComparer.OrdinalIgnoreCase))
        {
            _settings.FontFolders.Add(path);
            _settings.Save();
        }
    }

    private void AddTab(TabViewItem tab, ITabContent page, bool select)
    {
        Tabs.TabItems.Add(tab);
        _pages[tab] = page;
        if (select || Tabs.SelectedItem == null)
            Tabs.SelectedItem = tab;
    }

    private string TabHeader(string path) =>
        _settings.ShortTabNames ? new DirectoryInfo(path).Name : path;

    private void RemoveTab(TabViewItem tab)
    {
        int index = Tabs.TabItems.IndexOf(tab);
        if (index < 0) return;
        if (Tabs.SelectedIndex == index && Tabs.TabItems.Count > 1)
        {
            Tabs.SelectedIndex = index == 0 ? 1 : index - 1;
        }
        Tabs.TabItems.Remove(tab);
        if (tab == _duplicatesTab) _duplicatesTab = null;
        if (tab.Tag is string path)
        {
            _tabs.Remove(path);
            _settings.FontFolders.RemoveAll(f => string.Equals(f, path, StringComparison.OrdinalIgnoreCase));
            _settings.Save();
        }
        if (_pages.Remove(tab, out var page))
            page.Cleanup();
        if (Tabs.SelectedItem == null)
            PageHost.Content = null;
    }

    private void Tabs_TabCloseRequested(TabView sender, TabViewTabCloseRequestedEventArgs args)
    {
        RemoveTab(args.Tab);
    }

    private void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Tabs.SelectedItem is not TabViewItem tvi) return;
        var page = _pages[tvi];
        PageHost.Content = page.View;
        page.Activate();
        UpdateDeleteButton();
        UpdateUndoButton();
    }

    private void UpdateDeleteButton()
    {
        int n = CurrentPage?.SelectedItems.Count ?? 0;
        DeleteSelectedBtn.IsEnabled = n > 0;
        DeleteSelectedText.Text = n > 0 ? $"Delete selected ({n})" : "Delete selected";
    }

    private void UpdateUndoButton()
    {
        int n = CurrentPage?.UndoSize ?? 0;
        UndoBtn.IsEnabled = n > 0;
        UndoText.Text = n > 0 ? $"Undo ({n})" : "Undo";
    }

    #endregion

    #region Menu

    private void FoldersBtn_Click(object sender, RoutedEventArgs e)
    {
        if (MenuLayer.Visibility == Visibility.Visible)
        {
            CloseFoldersMenu();
            return;
        }

        // The menu is part of the window, so it is placed against the root grid instead of the
        // screen: it can never be drawn outside the app, which a flyout can. The layer itself is
        // still collapsed at this point, so its own size would read zero - measure the grid.
        Point below = FoldersBtn.TransformToVisual(RootGrid)
            .TransformPoint(new Point(0, FoldersBtn.ActualHeight + 4));
        // A long menu in a short window used to run out of screen; now it takes the room that is
        // left and scrolls, so no item can be cut off.
        MenuScroll.MaxHeight = Math.Max(200, RootGrid.ActualHeight - below.Y - 12);
        FoldersMenu.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        FoldersMenu.Margin = new Thickness(below.X, below.Y, 0, 0);

        MenuLayer.Visibility = Visibility.Visible;
        MenuAddFolder.Focus(FocusState.Programmatic);
    }

    private void CloseFoldersMenu()
    {
        MenuLayer.Visibility = Visibility.Collapsed;
        OrganizeSub.Visibility = Visibility.Collapsed;
        MenuOrganizeChevron.Glyph = "\uE70D";
    }

    private void MenuBackdrop_PointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        // The press stops here, so clicking away closes the menu without also activating whatever
        // sits under it - the way a flyout behaves.
        CloseFoldersMenu();
        e.Handled = true;
    }

    private void RootGrid_PreviewKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Escape && MenuLayer.Visibility == Visibility.Visible)
        {
            CloseFoldersMenu();
            e.Handled = true;
        }
    }

    private void MenuAddFolder_Click(object sender, RoutedEventArgs e)
    {
        CloseFoldersMenu();
        _ = AddFolderAsync();
    }

    private async Task AddFolderAsync()
    {
        string? folder = await PickFolderAsync();
        if (folder != null)
            AddTab(folder, select: true);
    }

    /// <summary>
    /// Asks for a folder with the app's own chooser. The shared Windows picker was replaced because
    /// its accept button stays disabled until one of the folders in its list is highlighted: after
    /// walking into the folder they wanted, users had no way to pick it. See <see cref="FolderBrowser"/>.
    /// </summary>
    private async Task<string?> PickFolderAsync()
    {
        if ((Content as FrameworkElement)?.XamlRoot is not XamlRoot root) return null;
        string? start = CurrentFolderPath ?? _settings.FontFolders.LastOrDefault();
        return await FolderBrowser.PickAsync(root, start);
    }

    private void TabAddButton_Click(TabView sender, object args)
    {
        MenuAddFolder_Click(sender, e: new RoutedEventArgs());
    }

    private void MenuAddWindows_Click(object sender, RoutedEventArgs e)
    {
        CloseFoldersMenu();
        AddTab(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), select: true);
    }

    private void MenuTabNames_Click(object sender, RoutedEventArgs e)
    {
        CloseFoldersMenu();
        _settings.ShortTabNames = !_settings.ShortTabNames;
        _settings.Save();
        MenuTabNamesText.Text = _settings.ShortTabNames ? "Long tab names" : "Short tab names";
        foreach (var (path, tab) in _tabs)
            tab.Header = TabHeader(path);
    }

    private void MenuThemeSystem_Click(object sender, RoutedEventArgs e) => SetTheme("System");
    private void MenuThemeLight_Click(object sender, RoutedEventArgs e) => SetTheme("Light");
    private void MenuThemeDark_Click(object sender, RoutedEventArgs e) => SetTheme("Dark");

    private void SetTheme(string mode)
    {
        CloseFoldersMenu();
        _settings.ThemeMode = mode;
        _settings.Save();
        ApplyTheme();
    }

    /// <summary>
    /// Repaints the whole window in the chosen theme. The root grid's <c>RequestedTheme</c> re-skins every
    /// control below it, but three things sit outside that tree and have to follow by hand: the Mica
    /// backdrop, which reads its tint from <c>SystemBackdropConfiguration</c>, the application theme that
    /// the framework paints the caption buttons with, and the tick marks in the menu.
    /// </summary>
    private void ApplyTheme()
    {
        ElementTheme theme = _settings.ThemeMode switch
        {
            "Light" => ElementTheme.Light,
            "Dark" => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        RootGrid.RequestedTheme = theme;
        // ActualTheme is what the tree resolved to, so "System" collapses to the real light-or-dark here.
        bool dark = RootGrid.ActualTheme == ElementTheme.Dark;
        _backdropConfig.Theme = dark ? SystemBackdropTheme.Dark : SystemBackdropTheme.Light;
        ApplyCaptionTheme(dark);
        MenuThemeSystemCheck.Opacity = _settings.ThemeMode == "System" ? 1 : 0;
        MenuThemeLightCheck.Opacity = _settings.ThemeMode == "Light" ? 1 : 0;
        MenuThemeDarkCheck.Opacity = _settings.ThemeMode == "Dark" ? 1 : 0;
    }

    /// <summary>
    /// The minimise/maximise/close buttons are not XAML: the framework paints them from
    /// <c>AppWindow.TitleBar</c>, which keeps its own colours after the rest of the window is re-themed.
    /// Without this the light theme showed white glyphs on a light bar and a black hover square.
    /// The application theme cannot be used instead — its setter throws 0x80131515 at any point in
    /// startup — and DWMWA_USE_IMMERSIVE_DARK_MODE was measured to leave the glyphs untouched.
    /// </summary>
    private void ApplyCaptionTheme(bool dark)
    {
        AppWindowTitleBar bar = AppWindow.TitleBar;
        Color glyph = dark ? Color.FromArgb(0xFF, 0xE4, 0xE4, 0xE4) : Color.FromArgb(0xFF, 0x1A, 0x1A, 0x1A);
        Color dim = dark ? Color.FromArgb(0x60, 0xE4, 0xE4, 0xE4) : Color.FromArgb(0x59, 0x1A, 0x1A, 0x1A);
        bar.ButtonBackgroundColor = Colors.Transparent;
        bar.ButtonForegroundColor = glyph;
        bar.ButtonHoverBackgroundColor = dark
            ? Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0x12, 0x00, 0x00, 0x00);
        bar.ButtonHoverForegroundColor = glyph;
        bar.ButtonPressedBackgroundColor = dark
            ? Color.FromArgb(0x0F, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0x0A, 0x00, 0x00, 0x00);
        bar.ButtonPressedForegroundColor = dim;
        bar.ButtonInactiveBackgroundColor = Colors.Transparent;
        bar.ButtonInactiveForegroundColor = dim;
    }

    private async void MenuOpenRecycleBin_Click(object sender, RoutedEventArgs e)
    {
        CloseFoldersMenu();
        string? error = FontDisposer.OpenRecycleBin();
        if (error == null) return;
        var dialog = new ContentDialog
        {
            // Window has no XamlRoot of its own in this SDK; the root element inside it does.
            XamlRoot = (Content as FrameworkElement)?.XamlRoot,
            Title = "Recycle Bin",
            Content = error,
            CloseButtonText = "OK",
        };
        await dialog.ShowAsync();
    }

    private void MenuCloseAll_Click(object sender, RoutedEventArgs e)
    {
        CloseFoldersMenu();
        foreach (var tab in Tabs.TabItems.Cast<TabViewItem>().ToList())
            RemoveTab(tab);
        _settings.FontFolders.Clear();
        _settings.Save();
    }

    private async void MenuAbout_Click(object sender, RoutedEventArgs e)
    {
        CloseFoldersMenu();
        string version = typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";

        var content = new StackPanel { Spacing = 10 };
        content.Children.Add(new TextBlock
        {
            Text = "Fluent Font Manager",
            FontSize = 22,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        });
        content.Children.Add(new TextBlock { Text = $"Version {version}" });
        content.Children.Add(new TextBlock
        {
            Text = "سازنده: SaeID",
            FlowDirection = FlowDirection.RightToLeft,
        });
        content.Children.Add(new HyperlinkButton
        {
            Content = "github.com/Mahantor",
            NavigateUri = new Uri("https://github.com/Mahantor"),
        });
        content.Children.Add(new TextBlock
        {
            Text =
                "نمایشگر و مدیریت فونت با رابط Fluent و پس‌زمینهٔ Mica.\n"
              + "• هر پوشه در یک تب مستقل باز می‌شود و فهرست توده‌توده و مجازی بارگذاری می‌شود، "
              + "پس مجموعه‌های چند هزار فونتی بدون هنگ‌کردن باز می‌شوند.\n"
              + "• پیش‌نمایش زندهٔ متن با آنتی‌الیاسینگ، از جمله فارسی، و نشانه‌گذاری گلیف‌هایی که فونت ندارد.\n"
              + "• پن‌گرام‌های آماده، جست‌وجو در نام فونت‌ها، اندازه، ضخامت، کج، زیرخط، خط‌خوردگی و رنگ متن و پس‌زمینه.\n"
              + "• حذف با کلید Delete یا دکمهٔ مخصوص به سطل بازیابی ویندوز، با دکمهٔ Undo و انتخاب خودکار کارت بعدی.\n"
              + "• گزینهٔ «پرسش قبل از حذف» و ذخیرهٔ تمام تنظیمات و اندازهٔ پنجره بین اجراها "
              + "در پوشهٔ %APPDATA%\\Fluent\\Fluent Font Manager.",
            TextWrapping = TextWrapping.Wrap,
            FlowDirection = FlowDirection.RightToLeft,
        });

        var dialog = new ContentDialog
        {
            XamlRoot = (Content as FrameworkElement)?.XamlRoot,
            Content = content,
            CloseButtonText = "OK",
        };
        await dialog.ShowAsync();
    }

    #endregion

    #region Duplicates and organizing

    /// <summary>Opens (or re-selects) the review page for files that carry the same family and cut.</summary>
    private void MenuDuplicates_Click(object sender, RoutedEventArgs e)
    {
        CloseFoldersMenu();
        if (_duplicatesTab != null && Tabs.TabItems.Contains(_duplicatesTab))
        {
            Tabs.SelectedItem = _duplicatesTab;
            return;
        }

        var page = new DuplicatesPage(CurrentFolderPath, PickFolderAsync);
        page.FilesDeleted += ForgetInTabs;
        page.FilesRestored += paths => RescanTabsOverlapping(page.FolderPath);
        var tab = new TabViewItem
        {
            Header = "Duplicates",
            IconSource = new FontIconSource { Glyph = "\uE8C8" },
        };
        AddTab(tab, page, select: true);
        _duplicatesTab = tab;
    }

    /// <summary>The organize item only opens and closes its two variants.</summary>
    private void MenuOrganize_Click(object sender, RoutedEventArgs e)
    {
        bool open = OrganizeSub.Visibility != Visibility.Visible;
        OrganizeSub.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        MenuOrganizeChevron.Glyph = open ? "\uE70E" : "\uE70D";
        if (open) MenuOrganizeBig.Focus(FocusState.Programmatic);
    }

    private void MenuOrganizeBig_Click(object sender, RoutedEventArgs e)
    {
        CloseFoldersMenu();
        _ = OrganizeAsync(minFiles: 3);
    }

    private void MenuOrganizeAll_Click(object sender, RoutedEventArgs e)
    {
        CloseFoldersMenu();
        _ = OrganizeAsync(minFiles: 1);
    }

    /// <summary>
    /// Sorts the loose font files of one folder into a subfolder per family, and folds the folders
    /// that split one family across weights back into it. Families with fewer than
    /// <paramref name="minFiles"/> files are left where they are.
    /// </summary>
    private async Task OrganizeAsync(int minFiles)
    {
        string? folder = CurrentFolderPath ?? await PickFolderAsync();
        if (folder == null) return;
        if (FontOrganizer.IsSystemFontFolder(folder))
        {
            await ShowNoteAsync("Organize fonts",
                "The Windows Fonts folder is left alone: the system expects its files to stay there.");
            return;
        }

        List<FontItem> items = await FontCatalog.CollectAsync(folder, CancellationToken.None);
        OrganizePlan plan = FontOrganizer.BuildPlan(folder, items, minFiles);
        OrganizePlan merges = FontOrganizer.BuildMergePlan(folder, minFiles);
        // One plan reaches the journal: running the two separately would let the second overwrite
        // the first, and Undo would only find half the moves.
        var whole = new OrganizePlan
        {
            SourceFolder = folder,
            Groups = plan.Groups.Concat(merges.Groups).ToList(),
        };
        if (whole.FileCount == 0)
        {
            await ShowNoteAsync("Organize fonts",
                minFiles > 1
                    ? $"Nothing to sort in {folder}.\nNo family there has {minFiles} files or more, "
                      + "and no split family folders need folding together."
                    : $"Nothing to sort in {folder}.\nOnly font files sitting directly in a folder, "
                      + "or in folders that split one family across weights, are moved.");
            return;
        }

        var ask = new ContentDialog
        {
            XamlRoot = (Content as FrameworkElement)?.XamlRoot,
            // Two groups can point at the same family folder (loose files plus the split folders),
            // so the heading counts folders rather than groups.
            Title = $"Move {whole.FileCount} file(s) into {whole.Groups.Select(g => g.FolderName).Distinct().Count()} folder(s)",
            Content = PlanPreview(whole),
            PrimaryButtonText = "Move",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await ask.ShowAsync() != ContentDialogResult.Primary) return;

        var (moved, errors) = await Task.Run(() => FontOrganizer.Execute(whole));
        RescanTabsOverlapping(folder);
        string report = $"{moved} file(s) moved into family folders inside {folder}.\n"
            + "Undo last organize puts them back.";
        if (errors.Count > 0)
            report += $"\n\n{errors.Count} could not be moved:\n" + string.Join("\n", errors.Take(6));
        await ShowNoteAsync("Organize fonts", report);
    }

    private void MenuUndoOrganize_Click(object sender, RoutedEventArgs e)
    {
        CloseFoldersMenu();
        _ = UndoOrganizeAsync();
    }

    private async Task UndoOrganizeAsync()
    {
        List<MoveRecord> journal = FontOrganizer.ReadJournal(out string folder);
        if (journal.Count == 0)
        {
            await ShowNoteAsync("Undo organize", "There is no organize run left to undo.");
            return;
        }

        var ask = new ContentDialog
        {
            XamlRoot = (Content as FrameworkElement)?.XamlRoot,
            Title = "Undo the last organize",
            Content = $"{journal.Count} file(s) will be moved back out of the family folders in {folder}.",
            PrimaryButtonText = "Move back",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await ask.ShowAsync() != ContentDialogResult.Primary) return;

        var (restored, errors) = await Task.Run(() => FontOrganizer.Undo(journal));
        RescanTabsOverlapping(folder);
        string report = $"{restored} file(s) are back where they were.";
        if (errors.Count > 0)
            report += $"\n\n{errors.Count} could not be moved back:\n" + string.Join("\n", errors.Take(6));
        await ShowNoteAsync("Undo organize", report);
    }

    private static FrameworkElement PlanPreview(OrganizePlan plan)
    {
        const int Show = 40;
        var text = new StringBuilder();
        foreach (OrganizeGroup group in plan.Groups.Take(Show))
        {
            if (group.SourceFolders.Count > 0)
            {
                string from = string.Join(" + ", group.SourceFolders.Select(Path.GetFileName));
                text.Append($"{group.FolderName}\\  <-  {from}  [{group.Paths.Count} file(s)]\n");
            }
            else
            {
                text.Append($"{group.FolderName}\\  <-  {group.Paths.Count} file(s)\n");
            }
        }
        if (plan.Groups.Count > Show)
            text.Append($"... and {plan.Groups.Count - Show} more folders\n");

        // The plan lines must not wrap: a family folder name is read as one unit, so the block
        // scrolls sideways instead. The note below is ordinary prose and wraps normally.
        var preview = new ScrollViewer
        {
            MaxHeight = 260,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new TextBlock
            {
                Text = text.ToString(),
                FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"),
                FontSize = 13,
                TextWrapping = TextWrapping.NoWrap,
                Margin = new Thickness(0, 0, 12, 0),
            },
        };
        var note = new TextBlock
        {
            Text = "Loose files go into their family folder; folders that split one family across "
                + "weights are folded into it. Anything deeper stays where it is. "
                + "Every move is journaled, so Undo last organize can put them back.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.75,
            Margin = new Thickness(0, 10, 0, 0),
        };
        return new StackPanel { MinWidth = 420, Children = { preview, note } };
    }

    /// <summary>Drops deleted files from every folder tab, whichever one held them.</summary>
    private void ForgetInTabs(IReadOnlyList<string> paths)
    {
        foreach (FolderPage page in FolderPages)
            page.ForgetFiles(paths);
    }

    /// <summary>Re-reads the tabs whose folder is the given one, inside it, or around it.</summary>
    private void RescanTabsOverlapping(string folder)
    {
        foreach (FolderPage page in FolderPages)
            if (Overlaps(page.FolderPath, folder)) page.Rescan();
    }

    private static bool Overlaps(string a, string b)
    {
        string x = a.TrimEnd('\\', '/'), y = b.TrimEnd('\\', '/');
        return string.Equals(x, y, StringComparison.OrdinalIgnoreCase)
            || x.StartsWith(y + '\\', StringComparison.OrdinalIgnoreCase)
            || y.StartsWith(x + '\\', StringComparison.OrdinalIgnoreCase);
    }

    private async Task ShowNoteAsync(string title, string message)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = (Content as FrameworkElement)?.XamlRoot,
            Title = title,
            Content = message,
            CloseButtonText = "OK",
        };
        await dialog.ShowAsync();
    }

    #endregion

    #region Toolbar

    private void PangramBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        int i = PangramBox.SelectedIndex;
        if (i < 0 || i >= Pangrams.Length) return;
        SampleBox.Text = Pangrams[i].Text;
        PreviewSettings.Instance.SampleText = Pangrams[i].Text;
        PangramBox.SelectedIndex = -1;
    }

    private void SampleBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is TextBox tb && !_syncingSize)
            PreviewSettings.Instance.SampleText = tb.Text;
    }

    private void SizeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_syncingSize || SizeBox == null) return;
        _syncingSize = true;
        SizeBox.Value = e.NewValue;
        PreviewSettings.Instance.FontSize = e.NewValue;
        _syncingSize = false;
    }

    private void SizeBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_syncingSize || SizeSlider == null || double.IsNaN(args.NewValue)) return;
        _syncingSize = true;
        SizeSlider.Value = args.NewValue;
        PreviewSettings.Instance.FontSize = args.NewValue;
        _syncingSize = false;
    }

    private void StyleTb_Checked(object sender, RoutedEventArgs e) => SetStyle(sender, true);
    private void StyleTb_Unchecked(object sender, RoutedEventArgs e) => SetStyle(sender, false);

    private void SetStyle(object sender, bool on)
    {
        if (sender is not ToggleButton tb || tb.Tag is not string tag) return;
        var s = PreviewSettings.Instance;
        switch (tag)
        {
            case "Bold": s.Bold = on; break;
            case "Italic": s.Italic = on; break;
            case "Underline": s.Underline = on; break;
            case "Strikeout": s.Strikeout = on; break;
        }
    }

    private void TextPicker_ColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        PreviewSettings.Instance.TextColor = args.NewColor;
        TextColorSwatch.Background = new SolidColorBrush(args.NewColor);
    }

    private void BackPicker_ColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        PreviewSettings.Instance.BackColor = args.NewColor;
        BackColorSwatch.Background = new SolidColorBrush(args.NewColor);
    }

    private void TextReset_Click(object sender, RoutedEventArgs e)
    {
        TextPicker.Color = Colors.Black;
        TextColorFlyout.Hide();
    }

    private void BackReset_Click(object sender, RoutedEventArgs e)
    {
        BackPicker.Color = Colors.White;
        BackColorFlyout.Hide();
    }

    private void AskBeforeDelete_Click(object sender, RoutedEventArgs e)
    {
        // Click only fires on user interaction, so the initial IsChecked assignment above cannot
        // write settings during construction.
        _settings.SkipDeleteConfirm = AskBeforeDeleteCb.IsChecked != true;
        _settings.Save();
    }

    private async void DeleteSelected_Click(object sender, RoutedEventArgs e)
    {
        await (CurrentPage?.DeleteSelectedAsync() ?? Task.CompletedTask);
    }

    private async void Undo_Click(object sender, RoutedEventArgs e)
    {
        await (CurrentPage?.UndoLastAsync() ?? Task.CompletedTask);
    }

    #endregion

    #region Window state

    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        _backdropConfig.IsInputActive = args.WindowActivationState != WindowActivationState.Deactivated;
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        _settings.SampleText = PreviewSettings.Instance.SampleText;
        _settings.FontSize = PreviewSettings.Instance.FontSize;
        _settings.Bold = PreviewSettings.Instance.Bold;
        _settings.Italic = PreviewSettings.Instance.Italic;
        _settings.Underline = PreviewSettings.Instance.Underline;
        _settings.Strikeout = PreviewSettings.Instance.Strikeout;
        _settings.TextColor = PreviewSettings.Instance.ColorToHex(PreviewSettings.Instance.TextColor);
        _settings.BackColor = PreviewSettings.Instance.ColorToHex(PreviewSettings.Instance.BackColor);
        OverlappedPresenter? presenter = AppWindow.Presenter as OverlappedPresenter;
        // Only the ordinary state reports a size worth remembering. A minimized window reports a
        // placeholder, and a maximized one reports the full-screen frame — saving that replaced the
        // user's working size with 1936x1048, so the next restore-down opened a screen-sized window
        // instead of the 1000x600 they had actually been using. The previous normal value stays.
        if (presenter != null
            && presenter.State != OverlappedPresenterState.Minimized
            && presenter.State != OverlappedPresenterState.Maximized)
        {
            _settings.WindowWidth = AppWindow.Size.Width;
            _settings.WindowHeight = AppWindow.Size.Height;
        }
        _settings.Maximized = presenter?.State == OverlappedPresenterState.Maximized;
        _settings.Save();
        _mica?.Dispose();
    }

    #endregion
}
