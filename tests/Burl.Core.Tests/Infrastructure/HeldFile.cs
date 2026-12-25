using System.Runtime.Versioning;
using Burl.Testing;
using Xunit.Sdk;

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

    /// <summary>The file is held from the moment on when git writes another one, until this is disposed. git needs to trust the repository.</summary>
    public static IDisposable HoldOnceGitWrites(TestRepository repository, string trigger, string path)
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
        {
            throw SkipException.ForSkip("Uses the permissions of a folder.");
        }

        var directory = Path.GetDirectoryName(repository.FullPath(path))!;
        repository.WriteFile(".git/info/attributes", trigger + " filter=hold\n");
        repository.Git("config", "filter.hold.smudge", $"chmod 555 '{directory}'; cat");
        return new ReadOnlyDirectory(directory, isReadOnly: false);
    }

    [UnsupportedOSPlatform("windows")]
    private sealed class ReadOnlyDirectory : IDisposable
    {
        private readonly string _path;
        private readonly UnixFileMode _mode;

        public ReadOnlyDirectory(string path, bool isReadOnly = true)
        {
            _path = path;
            _mode = File.GetUnixFileMode(path);
            if (isReadOnly)
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            }
        }

        public void Dispose() => File.SetUnixFileMode(_path, _mode);
    }
}
