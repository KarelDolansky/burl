using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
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

    /// <summary>Until disposed, the user may not delete the file.</summary>
    public static IDisposable Protect(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw SkipException.ForSkip("Only Windows has rights of its own for a file.");
        }

        return new ProtectedFile(path);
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

    /// <summary>Either right, that of the file or that of its folder, is enough to delete it.</summary>
    [SupportedOSPlatform("windows")]
    private sealed class ProtectedFile : IDisposable
    {
        private readonly FileInfo _file;
        private readonly FileSystemAccessRule _keepFile = Deny(FileSystemRights.Delete);
        private readonly FileSystemAccessRule _keepFiles = Deny(FileSystemRights.DeleteSubdirectoriesAndFiles);

        public ProtectedFile(string path)
        {
            _file = new FileInfo(path);
            Change(security => security.AddAccessRule(_keepFile), security => security.AddAccessRule(_keepFiles));
        }

        public void Dispose() => Change(security => security.RemoveAccessRule(_keepFile), security => security.RemoveAccessRule(_keepFiles));

        private static FileSystemAccessRule Deny(FileSystemRights rights) =>
            new(WindowsIdentity.GetCurrent().User!, rights, AccessControlType.Deny);

        private void Change(Action<FileSecurity> changeFile, Action<DirectorySecurity> changeDirectory)
        {
            var file = _file.GetAccessControl();
            changeFile(file);
            _file.SetAccessControl(file);
            var folder = _file.Directory!;
            var directory = folder.GetAccessControl();
            changeDirectory(directory);
            folder.SetAccessControl(directory);
        }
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
