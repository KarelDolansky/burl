namespace Burl.Core.Storage;

/// <summary>Directories of Burl that only the user reads. On Windows their parent, the user's profile, sees to that.</summary>
public static class PrivateDirectory
{
    /// <summary>Makes the directory, or takes the rights of others away from an existing one.</summary>
    public static void Create(string directory)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(directory);
            return;
        }

        const UnixFileMode OnlyUser = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        Directory.CreateDirectory(directory, OnlyUser);
        File.SetUnixFileMode(directory, OnlyUser);
    }
}
