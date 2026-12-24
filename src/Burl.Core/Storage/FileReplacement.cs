namespace Burl.Core.Storage;

/// <summary>Swaps a finished temporary file in for the file it replaces, so readers never see a partial file.</summary>
internal static class FileReplacement
{
    private const int Attempts = 5;

    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(50);

    /// <summary>
    /// Runs the replacement; on Windows again after a short pause, because a virus scanner or a backup that has one of
    /// the files open for a moment refuses it.
    /// </summary>
    public static async Task RunAsync(Action replace, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                replace();
                return;
            }
            catch (Exception ex) when (OperatingSystem.IsWindows() && attempt < Attempts && ex is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(Pause * attempt, cancellationToken);
            }
        }
    }
}
