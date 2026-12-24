using System.Text.Json;
using System.Text.Json.Serialization;

namespace FontViewer.Services;

public sealed class AppSettings
{
    public List<string> FontFolders { get; set; } = new();
    public bool ShortTabNames { get; set; } = true;
    public bool SkipDeleteConfirm { get; set; }
    public string SampleText { get; set; } = "The quick brown fox jumps over the lazy dog.";
    public double FontSize { get; set; } = 16;
    public bool Bold { get; set; }
    public bool Italic { get; set; }
    public bool Underline { get; set; }
    public bool Strikeout { get; set; }
    public string TextColor { get; set; } = "#FF000000";
    public string BackColor { get; set; } = "#FFFFFFFF";
    public double WindowWidth { get; set; } = 940;
    public double WindowHeight { get; set; } = 730;
    public bool Maximized { get; set; }

    /// <summary>"System", "Light" or "Dark". System follows Windows and needs no stored colour.</summary>
    public string ThemeMode { get; set; } = "System";

    /// <summary>
    /// The app's data folder: <c>%APPDATA%\Fluent\Fluent Font Manager</c>. Every folder an earlier build
    /// used is moved into it the first time the path is asked for, so upgrading never resets settings.
    /// </summary>
    public static string DataRoot { get; } = ResolveDataRoot();

    private const string DataFolderName = "Fluent Font Manager";

    private static string ResolveDataRoot()
    {
        string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string root = Path.Combine(roaming, "Fluent", DataFolderName);
        try
        {
            Directory.CreateDirectory(root);
            string[] legacy =
            [
                Path.Combine(roaming, "FluentFontManager"),
                Path.Combine(roaming, "FontViewer"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), DataFolderName),
            ];
            foreach (string folder in legacy)
                Migrate(folder, root);
        }
        catch { }
        return root;
    }

    /// <summary>Moves leftover files into <paramref name="root"/>, then drops the old folder if no file remains.</summary>
    private static void Migrate(string from, string root)
    {
        if (!Directory.Exists(from)) return;
        foreach (string file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            string dest = Path.Combine(root, Path.GetRelativePath(from, file));
            if (File.Exists(dest)) continue;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Move(file, dest);
            }
            catch { }
        }
        try
        {
            if (!Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories).Any())
                Directory.Delete(from, recursive: true);
        }
        catch { }
    }

    [JsonIgnore]
    public static string FilePath => Path.Combine(DataRoot, "settings.json");

    /// <summary>The instance the open window owns, so a page can read an option without loading the file again.</summary>
    public static AppSettings Current { get; set; } = new();

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                // Missing folders are deliberately kept: this drive is USB, so one launch while it
                // is still spinning up used to prune the list in memory and the next Save() wrote
                // the shortened list back, losing the folder for good. AddTab skips a folder that
                // is not there, so an offline entry simply opens no tab until the drive returns.
                if (JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) is AppSettings s)
                    return s;
                Quarantine();
            }
        }
        catch
        {
            Quarantine();
        }
        return new AppSettings();
    }

    /// <summary>
    /// A settings file that exists but cannot be read is moved aside instead of being left in place,
    /// because the next Save() would overwrite it and the last known folders and options would be gone.
    /// </summary>
    private static void Quarantine()
    {
        try
        {
            string bad = FilePath + ".bad";
            if (File.Exists(bad)) File.Delete(bad);
            File.Move(FilePath, bad);
        }
        catch { }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            string json = JsonSerializer.Serialize(this, JsonOpts);
            // Writing the real file directly meant a truncation with no content behind it: closing the
            // window during the final save left a settings.json of NUL bytes. The temp file is closed
            // and flushed first, so the rename swaps one complete file for another.
            string temp = FilePath + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, FilePath, overwrite: true);
        }
        catch { }
    }
}
