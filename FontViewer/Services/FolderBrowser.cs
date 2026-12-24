using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace FontViewer.Services;

/// <summary>
/// The app's own folder chooser.
///
/// Windows' shared picker cannot be used for this: its "Select Folder" button stays disabled until
/// something in its list is highlighted, so a user who has just walked into the folder they want -
/// the normal way to reach it - finds the button dead and no way to say "this one". Here the folder
/// on screen is always the answer, and the button that accepts it is always live.
///
/// The list drills in rather than selects, so one click is enough to move down and the ".." entry
/// moves back up. The path box takes typed or pasted paths as well.
/// </summary>
public static class FolderBrowser
{
    private const string ThisPc = "";

    private sealed record Entry(string Name, string Path);

    public static async Task<string?> PickAsync(XamlRoot root, string? start = null)
    {
        string current = Clean(start) ?? ThisPc;

        var pathBox = new TextBox { Text = Display(current), Margin = new Thickness(0, 0, 0, 8) };
        var status = new TextBlock
        {
            Text = Hint,
            FontSize = 12,
            Opacity = 0.7,
            TextWrapping = TextWrapping.Wrap,
        };
        var list = new ListView
        {
            Height = 300,
            MinWidth = 460,
            IsItemClickEnabled = true,
            SelectionMode = ListViewSelectionMode.None,
            Margin = new Thickness(0, 0, 0, 8),
        };

        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = "Choose a folder",
            Content = new StackPanel { Children = { pathBox, list, status } },
            PrimaryButtonText = "Select this folder",
            SecondaryButtonText = "This PC",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };

        async Task LoadAsync(string folder)
        {
            current = folder;
            pathBox.Text = Display(folder);
            status.Text = Hint;
            list.IsEnabled = false;
            List<Entry> entries = await Task.Run(() => Children(folder));
            list.Items.Clear();
            foreach (Entry entry in entries)
                list.Items.Add(new TextBlock { Text = entry.Name, Tag = entry.Path });
            if (entries.Count == 0)
                status.Text = folder == ThisPc ? "No drive is ready." : "This folder has no subfolders.";
            list.IsEnabled = true;
        }

        void EnterTyped()
        {
            string? typed = Clean(pathBox.Text);
            if (typed != null && Directory.Exists(typed))
            {
                _ = LoadAsync(typed);
                return;
            }
            status.Text = "That path is not a folder that exists.";
        }

        list.ItemClick += (sender, args) =>
        {
            if (args.ClickedItem is TextBlock { Tag: string path }) _ = LoadAsync(path);
        };
        pathBox.KeyDown += (_, args) =>
        {
            if (args.Key != Windows.System.VirtualKey.Enter) return;
            args.Handled = true;
            EnterTyped();
        };

        // "This PC" and a rejected path both keep the dialog open: only a real folder closes it.
        dialog.SecondaryButtonClick += (sender, args) =>
        {
            args.Cancel = true;
            _ = LoadAsync(ThisPc);
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            string? typed = Clean(pathBox.Text);
            if (typed != null && Directory.Exists(typed)) current = typed;
            else if (!Directory.Exists(current))
            {
                args.Cancel = true;
                status.Text = "Type a folder path and press Enter, or open a folder first.";
            }
        };

        if (!Directory.Exists(current)) current = ThisPc;
        await LoadAsync(current);
        return await dialog.ShowAsync() == ContentDialogResult.Primary ? current : null;
    }

    private const string Hint = "Open a folder to go into it, or type a path and press Enter.";

    private static string Display(string folder) => folder == ThisPc ? "This PC" : folder;

    /// <summary>The path without the quotes and trailing slashes a pasted one brings along.</summary>
    private static string? Clean(string? path)
    {
        string s = (path ?? "").Trim().Trim('"').Trim();
        if (s.Length == 0) return null;
        while (s.Length > 2 && (s.EndsWith('\\') || s.EndsWith('/'))) s = s[..^1];
        // "C:" on its own means the current directory on that drive, so it has to stay "C:\".
        if (s.Length == 2 && s[1] == ':' && char.IsLetter(s[0])) s += '\\';
        return s;
    }

    private static List<Entry> Children(string folder)
    {
        var entries = new List<Entry>();
        if (folder == ThisPc)
        {
            foreach (DriveInfo drive in SafeDrives())
            {
                string root = drive.RootDirectory.FullName;
                string label = drive.IsReady ? SafeVolumeLabel(drive) : "";
                string kind = label.Length == 0 ? drive.DriveType.ToString() : label;
                entries.Add(new Entry($"{root} {kind}", root));
            }
            return entries;
        }

        entries.Add(new Entry("..  (up)", Parent(folder)));
        try
        {
            foreach (string dir in Directory.GetDirectories(folder))
            {
                string name = Path.GetFileName(dir.TrimEnd('\\', '/'));
                if (name.Length == 0) continue;   // a drive root reached through a mount point
                entries.Add(new Entry(name, Clean(dir) ?? dir));
            }
        }
        catch
        {
            // A folder that cannot be read simply shows nothing below the ".." entry.
        }
        entries.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return entries;
    }

    private static string Parent(string folder)
    {
        string s = Clean(folder) ?? ThisPc;
        if (s.Length == 0 || IsDriveRoot(s)) return ThisPc;
        string? up = Path.GetDirectoryName(s);
        if (up == null || up.Length == 0) return ThisPc;
        return IsDriveRoot(Clean(up) ?? up) ? ThisPc : (Clean(up) ?? ThisPc);
    }

    private static bool IsDriveRoot(string path) =>
        path.Length == 3 && path[1] == ':' && (path[2] == '\\' || path[2] == '/');

    private static DriveInfo[] SafeDrives()
    {
        try
        {
            return DriveInfo.GetDrives();
        }
        catch
        {
            return Array.Empty<DriveInfo>();
        }
    }

    private static string SafeVolumeLabel(DriveInfo drive)
    {
        try
        {
            return (drive.VolumeLabel ?? "").Trim();
        }
        catch
        {
            return "";
        }
    }
}
