using Burl.Core.Tests.Infrastructure;
using Burl.Core.Writing;
using Burl.Testing;
using Xunit.Sdk;

namespace Burl.Core.Tests.Writing;

public sealed class LockedFileTests : IDisposable
{
    private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    /// <summary>A usual umask takes the right of the group to write from a new file.</summary>
    private const UnixFileMode Shared = Private | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.OtherRead;

    private readonly string _directory = Directory.CreateTempSubdirectory("burl-locked-").FullName;

    public void Dispose() => TestDirectory.Delete(_directory);

    [Fact]
    public async Task ReplaceAsync_KeepsTheRightsThatANewFileWouldNotHave()
    {
        if (OperatingSystem.IsWindows())
        {
            throw SkipException.ForSkip("Windows takes the rights from the folder.");
        }

        var file = Path.Combine(_directory, "config");
        await File.WriteAllTextAsync(file, "one\n", TestContext.Current.CancellationToken);
        File.SetUnixFileMode(file, Shared);

        await LockedFile.ReplaceAsync(file, "two\n"u8.ToArray(), () => { }, TestContext.Current.CancellationToken);

        File.GetUnixFileMode(file).ShouldBe(Shared);
    }

    /// <summary>A folder stands for a lock that is gone before anybody looks for the file: both exist only for the attempt.</summary>
    [Fact]
    public async Task ReplaceAsync_SaysThatTheFileIsLocked_AlsoWhenTheLockIsNotSeenAfterwards()
    {
        if (OperatingSystem.IsWindows())
        {
            throw SkipException.ForSkip("Windows denies the access to a folder instead of saying that the name exists.");
        }

        var file = Path.Combine(_directory, "config");
        await File.WriteAllTextAsync(file, "one\n", TestContext.Current.CancellationToken);
        Directory.CreateDirectory(file + ".lock");

        await Should.ThrowAsync<RepositoryLockedException>(() => LockedFile.ReplaceAsync(file, "two\n"u8.ToArray(), () => { }, TestContext.Current.CancellationToken));

        (await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken)).ShouldBe("one\n");
    }

    [Fact]
    public async Task ReplaceAsync_WhatOnlyTheUserMayReadIsNeverOpenToOthers()
    {
        if (OperatingSystem.IsWindows())
        {
            throw SkipException.ForSkip("Windows takes the rights from the folder.");
        }

        var file = Path.Combine(_directory, "config");
        await File.WriteAllTextAsync(file, "one\n", TestContext.Current.CancellationToken);
        File.SetUnixFileMode(file, Private);
        UnixFileMode? written = null;

        await LockedFile.ReplaceAsync(file, "two\n"u8.ToArray(), LookAtTheLock, TestContext.Current.CancellationToken);

        written.ShouldBe(Private);
        File.GetUnixFileMode(file).ShouldBe(Private);
        (await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken)).ShouldBe("two\n");

        void LookAtTheLock()
        {
            if (!OperatingSystem.IsWindows())
            {
                written = File.GetUnixFileMode(file + ".lock");
            }
        }
    }
}
