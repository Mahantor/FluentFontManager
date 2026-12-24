using System.IO;
using System.Runtime.InteropServices;

namespace FontViewer.Services;

/// <summary>
/// Deletes font files through the shell so they land in the Windows Recycle Bin, and puts them back
/// with the bin's own Undelete command. Nothing in the API set restores a single item
/// (IFileOperation and SHFileOperation only delete), so the shell verb is the only route that works.
/// Both directions run on a dedicated STA thread, because the shell objects behind them are
/// apartment-threaded and the delete can raise a warning dialog of its own.
/// </summary>
public static class FontDisposer
{
    private const uint FoDelete = 3;
    private const ushort FofSilent = 0x0004;
    private const ushort FofNoConfirmation = 0x0010;
    private const ushort FofAllowUndo = 0x0040;
    private const ushort FofNoErrorUi = 0x0400;
    private const ushort FofWantNukeWarning = 0x4000;
    private const int RecycleBinNamespace = 0xA;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileOp
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperationW(ref FileOp lpFileOp);

    /// <summary>Sends the files to the Recycle Bin and reports which ones really left the disk.</summary>
    public static (string? Error, List<string> Deleted) DeleteToRecycleBin(IReadOnlyList<string> paths)
    {
        var present = paths.Where(File.Exists).ToList();
        if (present.Count == 0)
            return ("The files are already gone from disk.", new List<string>());

        string? error = OnStaThread(() => ShellDelete(present), "Windows Shell could not be started.");
        if (error != null) return (error, new List<string>());

        var gone = present.Where(p => !File.Exists(p)).ToList();
        if (gone.Count == 0)
            return ("Windows did not move any of the selected files to the Recycle Bin.", new List<string>());
        return (null, gone);
    }

    private static string? ShellDelete(List<string> paths)
    {
        var op = new FileOp
        {
            // No owner window: the worker thread has none. Every prompt is suppressed except the
            // "will be deleted permanently" warning, for files the bin cannot hold.
            hwnd = IntPtr.Zero,
            wFunc = FoDelete,
            pFrom = string.Join('\0', paths) + "\0\0",
            fFlags = FofAllowUndo | FofSilent | FofNoConfirmation | FofNoErrorUi | FofWantNukeWarning,
        };
        int rc = SHFileOperationW(ref op);
        if (rc != 0) return $"The shell refused the delete (code 0x{rc:X}).";
        if (op.fAnyOperationsAborted) return "The delete was cancelled.";
        return null;
    }

    /// <summary>
    /// Restores files from the Recycle Bin, matched by name and the folder they were deleted from.
    /// The shell restores on its own schedule, so each path is waited for before the next is tried.
    /// </summary>
    public static (int Restored, string? Error) RestoreFromRecycleBin(IReadOnlyList<string> originalPaths)
    {
        var waiting = originalPaths.Where(p => !File.Exists(p)).ToList();
        if (waiting.Count == 0) return (0, null);
        return OnStaThread(
            () => UndeleteAll(waiting),
            (0, "Windows Shell could not be started."));
    }

    private static (int Restored, string? Error) UndeleteAll(List<string> waiting)
    {
        object? shell;
        try
        {
            Type? shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType == null) return (0, "Windows Shell automation is not available on this system.");
            shell = Activator.CreateInstance(shellType);
        }
        catch (Exception ex)
        {
            return (0, "The Recycle Bin could not be opened: " + ex.Message);
        }
        if (shell == null) return (0, "The Recycle Bin could not be opened.");

        dynamic bin = ((dynamic)shell).NameSpace(RecycleBinNamespace);
        if (bin == null) return (0, "The Recycle Bin could not be opened.");

        int restored = 0;
        foreach (dynamic entry in bin.Items())
        {
            if (waiting.Count == 0) break;
            string? path = MatchBinEntry(entry, waiting);
            if (path == null) continue;
            if (!Undelete(entry, path)) continue;
            waiting.Remove(path);
            restored++;
        }

        string? error = waiting.Count == 0
            ? null
            : "Windows could not restore:\n" + string.Join("\n", waiting)
              + "\nOpen the Recycle Bin and use its Restore command.";
        return (restored, error);
    }

    /// <summary>The deleted path this Recycle Bin entry stands for, or null when it is not one of ours.</summary>
    private static string? MatchBinEntry(dynamic entry, List<string> waiting)
    {
        string name;
        string? from;
        try
        {
            name = (string)entry.Name;
            from = (string?)entry.ExtendedProperty("System.Recycle.DeletedFrom");
        }
        catch
        {
            return null;
        }
        return waiting.FirstOrDefault(p =>
            string.Equals(Path.GetFileName(p), name, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(Path.GetDirectoryName(p), from, StringComparison.OrdinalIgnoreCase));
    }

    private static bool Undelete(dynamic entry, string originalPath)
    {
        try
        {
            entry.InvokeVerb("Undelete");
        }
        catch
        {
            // The canonical verb name is not always accepted; the verb list below is the fallback.
        }
        if (WaitUntilRestored(originalPath)) return true;

        foreach (dynamic verb in entry.Verbs())
        {
            string label = ((string)verb.Name).Replace("&", string.Empty);
            if (!label.Contains("ndelete", StringComparison.OrdinalIgnoreCase) &&
                !label.Contains("estore", StringComparison.OrdinalIgnoreCase)) continue;
            try { verb.DoIt(); } catch { continue; }
            if (WaitUntilRestored(originalPath)) return true;
        }
        return false;
    }

    private static bool WaitUntilRestored(string path)
    {
        for (int attempt = 0; attempt < 40 && !File.Exists(path); attempt++) Thread.Sleep(100);
        return File.Exists(path);
    }

    /// <summary>
    /// Opens the Recycle Bin in Explorer, so files can be recovered or purged by hand.
    /// The shell verb is required: launching "explorer.exe shell:::{clsid}" returns without
    /// an error but never shows a window.
    /// </summary>
    public static string? OpenRecycleBin()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "shell:RecycleBinFolder") { UseShellExecute = true });
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    private static T OnStaThread<T>(Func<T> work, T failure)
    {
        T result = failure;
        var thread = new Thread(() => result = work()) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        try
        {
            thread.Start();
            thread.Join(TimeSpan.FromMinutes(2));
        }
        catch
        {
            return failure;
        }
        return result;
    }
}
