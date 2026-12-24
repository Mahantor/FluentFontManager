using Microsoft.UI.Xaml;

namespace FontViewer;

public partial class App : Application
{
    public static Window? MainWindow { get; private set; }

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            // DataTemplate StaticResource lookups only see the template root and App resources,
            // so the shared settings instance must live here, not in the page dictionary.
            // Must be set in OnLaunched: Application.Resources is not usable in the App ctor.
            Resources["Settings"] = Models.PreviewSettings.Instance;
            // Deliberately no Application.Current.RequestedTheme here: the Windows App SDK throws
            // 0x80131515 for that setter at any point in the launch, so the theme is applied per window
            // (MainWindow.ApplyTheme) and the caption buttons follow through AppWindow.TitleBar.
            MainWindow = new MainWindow();
            MainWindow.Activate();
        }
        catch (Exception ex)
        {
            File.WriteAllText(
                Path.Combine(Path.GetTempPath(), "FluentFontManager_startup_error.txt"), ex.ToString());
            throw;
        }
    }
}
