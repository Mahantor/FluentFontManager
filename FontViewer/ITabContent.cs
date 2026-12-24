using Microsoft.UI.Xaml;

namespace FontViewer;

/// <summary>What a tab needs from the page it hosts.</summary>
public interface ITabContent
{
    /// <summary>The control the tab shows.</summary>
    FrameworkElement View { get; }

    /// <summary>Called the first time the tab becomes visible.</summary>
    void Activate();

    /// <summary>Called when the tab closes: stop background work and drop handlers.</summary>
    void Cleanup();

    /// <summary>Folder the tab works on. Empty when it has none yet.</summary>
    string FolderPath { get; }
}
