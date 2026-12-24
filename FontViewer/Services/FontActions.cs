using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace FontViewer.Services;

/// <summary>
/// The per-file commands a font card offers: show the file in Explorer, put it on the clipboard,
/// hand it to the shell's font installer.
///
/// All three go through the shell rather than reimplementing the behaviour, so the result is what
/// the same command in Explorer produces: the clipboard carries real files (CF_HDROP), so pasting
/// into Explorer copies them, and the installer is Windows' own, which puts the font where the
/// system expects it without needing administrator rights.
/// </summary>
public static class FontActions
{
    private const uint CfHdrop = 15;
    private const uint Ghnd = 0x0042;

    [StructLayout(LayoutKind.Sequential)]
    private struct DropFiles
    {
        public uint Offset;   // bytes from the start of the struct to the file list
        public int X;
        public int Y;
        public uint Nc;       // coordinates are in screen space
        public uint Wide;     // the list is Unicode
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(IntPtr newOwner);

    [DllImport("user32.dll")]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll")]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint format, IntPtr data);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalLock(IntPtr handle);

    [DllImport("kernel32.dll")]
    private static extern bool GlobalUnlock(IntPtr handle);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalFree(IntPtr handle);

    /// <summary>Opens the file's folder with the file selected.</summary>
    public static string? OpenLocation(string path)
    {
        if (!File.Exists(path)) return "The file is no longer on disk.";
        try
        {
            // Explorer always exits with an error code, even when it did the job, so the exit code
            // says nothing: the call itself is the only thing worth checking.
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"")
            { UseShellExecute = true });
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    /// <summary>Puts the files on the clipboard as a file drop list, the way Explorer copies them.</summary>
    public static string? CopyToClipboard(IReadOnlyList<string> paths)
    {
        var present = paths.Where(File.Exists).ToList();
        if (present.Count == 0) return "The files are no longer on disk.";

        // Double-null-terminated list, after the header.
        string list = string.Join('\0', present) + "\0\0";
        int header = Marshal.SizeOf<DropFiles>();
        int bytes = header + (list.Length + 1) * 2;

        IntPtr global = GlobalAlloc(Ghnd, (UIntPtr)bytes);
        if (global == IntPtr.Zero) return "Out of memory for the clipboard.";
        try
        {
            IntPtr locked = GlobalLock(global);
            if (locked == IntPtr.Zero) return "The clipboard block could not be locked.";
            try
            {
                var headerValue = new DropFiles { Offset = (uint)header, Wide = 1 };
                Marshal.StructureToPtr(headerValue, locked, false);
                Marshal.Copy(list.ToCharArray(), 0, locked + header, list.Length);
            }
            finally
            {
                GlobalUnlock(global);
            }

            if (!OpenClipboard(IntPtr.Zero)) return "Another program is holding the clipboard open.";
            bool owned = false;
            try
            {
                EmptyClipboard();
                // On success the clipboard owns the block, so it must not be freed below.
                owned = SetClipboardData(CfHdrop, global) != IntPtr.Zero;
                if (!owned) return "The files could not be placed on the clipboard.";
            }
            finally
            {
                CloseClipboard();
                if (!owned) GlobalFree(global);
            }
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    /// <summary>
    /// Runs the shell's own Install command on each file, the same item right-clicking a font in
    /// Explorer shows. It installs per user, so no elevation prompt appears.
    ///
    /// ShellExecute with an "install" verb cannot be used: on current Windows the font classes
    /// register only "preview" and "print" verbs, and Install comes from a context-menu extension
    /// that has no verb string at all. So the menu itself has to be built and its item invoked.
    /// </summary>
    public static (int Asked, string? Error) Install(IReadOnlyList<string> paths)
    {
        int asked = 0;
        string? error = null;
        foreach (string path in paths)
        {
            if (!File.Exists(path)) continue;
            string? result = InstallOne(path);
            if (result == null) asked++;
            else error ??= result;
        }
        return (asked, error);
    }

    /// <summary>
    /// Hands the file to Explorer's Install command.
    ///
    /// The call must not be moved onto a hand-made STA thread: a thread with no message loop makes
    /// the shell verb return without doing anything, which is how a working install looked like a
    /// failure here. On a pool thread COM spins up its own pumping apartment for the shell object,
    /// and that is what the command needs.
    /// </summary>
    private static string? InstallOne(string path)
    {
        try
        {
            Type? type = Type.GetTypeFromProgID("Shell.Application");
            if (type == null) return "Windows' file commands are not available on this system.";
            dynamic shell = Activator.CreateInstance(type)!;
            dynamic? folder = shell.Namespace(Path.GetDirectoryName(path));
            if (folder == null) return "Explorer could not open the folder that holds the file.";
            dynamic? item = folder.ParseName(Path.GetFileName(path));
            if (item == null) return $"{Path.GetFileName(path)}: Explorer does not see the file.";
            foreach (dynamic verb in item.Verbs())
            {
                // Names arrive with the accelerator marker and a trailing space, e.g. "&Install ".
                string name = ((string)verb.Name).Replace("&", "").Trim();
                if (name != "Install") continue;
                // Windows names the installed copy after the font face, not after the file, so the
                // only way to learn what the command did is to compare the table around it: DoIt
                // itself reports nothing, and without this a silent no-op looked like a success.
                Dictionary<string, string> before = UserFontTable();
                verb.DoIt();
                return AddedToUserFontTable(before) ? null
                    : $"{Path.GetFileName(path)}: Windows did not add it to your fonts.";
            }
            return $"{Path.GetFileName(path)}: Windows offered no Install command for it.";
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    private const string UserFontsKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts";

    /// <summary>The per-user font table: what Windows calls each face and where its copy lives.</summary>
    private static Dictionary<string, string> UserFontTable()
    {
        var table = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(UserFontsKey);
            if (key == null) return table;
            foreach (string name in key.GetValueNames())
                if (key.GetValue(name) is string value)
                    table[name] = value;
        }
        catch
        {
        }
        return table;
    }

    /// <summary>Waits up to ten seconds for the install to show in the table.</summary>
    private static bool AddedToUserFontTable(Dictionary<string, string> before)
    {
        for (int attempt = 0; attempt < 50; attempt++)
        {
            Dictionary<string, string> now = UserFontTable();
            foreach ((string name, string value) in now)
            {
                if (!before.TryGetValue(name, out string? was) || was != value) return true;
            }
            Thread.Sleep(200);
        }
        return false;
    }
}
