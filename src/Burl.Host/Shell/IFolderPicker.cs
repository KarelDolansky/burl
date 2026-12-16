namespace Burl.Host.Shell;

/// <summary>The native folder dialog of the window. The browser mode has none.</summary>
internal interface IFolderPicker
{
    bool IsAvailable { get; }

    /// <summary>Shows the dialog; returns the chosen directory, or <c>null</c> when the user cancelled.</summary>
    /// <exception cref="InvalidOperationException">No dialog is available.</exception>
    Task<string?> PickFolderAsync(string title);
}
