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

        SkipForRoot();
        return new ChangedMode(Path.GetDirectoryName(path)!, UnixFileMode.UserRead | UnixFileMode.UserExecute);
    }

    /// <summary>Until disposed, nobody can read the file, like one that a virus scanner looks at on Windows.</summary>
    public static IDisposable HideContent(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        }

        SkipForRoot();
        return new ChangedMode(path, UnixFileMode.None);
    }

    /// <summary>Skips the test where nothing can be held. A test that holds a file while Burl runs asks before it starts Burl.</summary>
    public static void SkipForRoot() =>
        Assert.SkipWhen(!OperatingSystem.IsWindows() && Environment.IsPrivilegedProcess, "Permissions do not stop root.");

    /// <summary>Until disposed, the user may not delete the file.</summary>
    public static IDisposable Protect(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw SkipException.ForSkip("Only Windows has rights of its own for a file.");
        }

        return new ProtectedFile(path);
    }

    /// <summary>
    /// Whether this process and the programs it starts delete a file in spite of <see cref="Protect"/>. The shell of Git for
    /// Windows gives an administrator's programs the privilege for backups.
    /// </summary>
    public static bool ProtectionIsIgnored()
    {
        var directory = Directory.CreateTempSubdirectory("burl-protected-").FullName;
        try
        {
            var file = Path.Combine(directory, "f.txt");
            File.WriteAllText(file, "");
            using (Protect(file))
            {
                try
                {
                    File.Delete(file);
                    return true;
                }
                catch (UnauthorizedAccessException)
                {
                    return false;
                }
            }
        }
        finally
        {
            TestDirectory.Delete(directory);
        }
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
        return new ChangedMode(directory, mode: null);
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
            if (File.Exists(_file.FullName))
            {
                var file = _file.GetAccessControl();
                changeFile(file);
                _file.SetAccessControl(file);
            }

            var folder = _file.Directory!;
            var directory = folder.GetAccessControl();
            changeDirectory(directory);
            folder.SetAccessControl(directory);
        }
    }

    /// <summary>Has its own mode back once disposed.</summary>
    [UnsupportedOSPlatform("windows")]
    private sealed class ChangedMode : IDisposable
    {
        private readonly string _path;
        private readonly UnixFileMode _mode;

        /// <param name="path">A file or folder.</param>
        /// <param name="mode">The mode until then; null to let something else change it.</param>
        public ChangedMode(string path, UnixFileMode? mode)
        {
            _path = path;
            _mode = File.GetUnixFileMode(path);
            if (mode is { } changed)
            {
                File.SetUnixFileMode(path, changed);
            }
        }

        public void Dispose() => File.SetUnixFileMode(_path, _mode);
    }
}
