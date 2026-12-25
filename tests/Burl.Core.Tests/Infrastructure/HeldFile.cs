using System.Runtime.Versioning;

namespace Burl.Core.Tests.Infrastructure;

internal static class HeldFile
{
    /// <summary>Until disposed, the file can be read but not replaced or deleted, like one another program holds open on Windows.</summary>
    public static IDisposable Hold(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        }

        Assert.SkipWhen(Environment.IsPrivilegedProcess, "Permissions do not stop root.");
        return new ReadOnlyDirectory(Path.GetDirectoryName(path)!);
    }

    [UnsupportedOSPlatform("windows")]
    private sealed class ReadOnlyDirectory : IDisposable
    {
        private readonly string _path;
        private readonly UnixFileMode _mode;

        public ReadOnlyDirectory(string path)
        {
            _path = path;
            _mode = File.GetUnixFileMode(path);
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        public void Dispose() => File.SetUnixFileMode(_path, _mode);
    }
}
