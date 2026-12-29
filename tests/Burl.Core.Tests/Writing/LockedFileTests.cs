using Burl.Core.Tests.Infrastructure;
using Burl.Core.Writing;
using Burl.Testing;
using Xunit.Sdk;

namespace Burl.Core.Tests.Writing;

public sealed class LockedFileTests : IDisposable
{
    private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private readonly string _directory = Directory.CreateTempSubdirectory("burl-locked-").FullName;

    public void Dispose() => TestDirectory.Delete(_directory);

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
