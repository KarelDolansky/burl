using Burl.Core.Content;
using Burl.Testing;

namespace Burl.Core.Tests.Content;

/// <summary>Swaps that fail halfway, which only a file system without a rename in one step does.</summary>
public sealed class WorkingTreeFileSwapTests : IDisposable
{
    private readonly DirectoryInfo _directory;
    private readonly string _target;
    private readonly string _temporary;

    public WorkingTreeFileSwapTests()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Elsewhere a rename never deletes the target first, and there is one attempt.");
        _directory = Directory.CreateTempSubdirectory("burl-swap-");
        _target = Path.Combine(_directory.FullName, "target.txt");
        _temporary = Path.Combine(_directory.FullName, "temporary");
        File.WriteAllText(_target, "one\n");
        File.WriteAllText(_temporary, "two\n");
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => TestDirectory.Delete(_directory.FullName);

    [Fact]
    public async Task TargetThatTheSwapDeletes_GetsTheNewContent()
    {
        var swaps = 0;

        await SwapInAsync(() =>
        {
            swaps++;
            File.Delete(_target);
        });

        swaps.ShouldBe(1);
        await ShouldBeReplacedAsync();
    }

    [Fact]
    public async Task TargetThatTheSwapDeletesWhileItIsOpen_GetsTheNewContentOnceItIsClosed()
    {
        var closing = Task.CompletedTask;

        await SwapInAsync(() => closing = CloseSoonAsync(DeleteWhileOpen()));

        await closing;
        await ShouldBeReplacedAsync();

        static async Task CloseSoonAsync(FileStream open)
        {
            await Task.Delay(75, Token);
            await open.DisposeAsync();
        }
    }

    [Fact]
    public async Task TargetThatACancelledSwapDeletes_GetsTheNewContent()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);

        await SwapInAsync(
            () =>
            {
                File.Delete(_target);
                cancellation.Cancel();
            },
            cancellation.Token);

        await ShouldBeReplacedAsync();
    }

    [Fact]
    public async Task TargetThatStaysLost_LeavesTheNewContentAndSaysWhere()
    {
        FileStream? open = null;
        try
        {
            var failure = await Should.ThrowAsync<IOException>(() => SwapInAsync(() => open = DeleteWhileOpen()));

            failure.Message.ShouldContain("'target.txt'");
            failure.Message.ShouldContain("'temporary'");
            (await File.ReadAllTextAsync(_temporary, Token)).ShouldBe("two\n");
        }
        finally
        {
            open?.Dispose();
        }
    }

    [Fact]
    public async Task TargetThatAnotherProgramDeletesBetweenTheAttempts_StaysDeleted()
    {
        var swaps = 0;
        var deletion = Task.CompletedTask;

        await Should.ThrowAsync<FileChangedOnDiskException>(() => SwapInAsync(() =>
        {
            if (++swaps == 3)
            {
                deletion = DeleteSoonAsync(_target);
            }
        }));

        await deletion;
        _directory.EnumerateFiles().ShouldBeEmpty();

        static async Task DeleteSoonAsync(string location)
        {
            await Task.Delay(75, Token);
            File.Delete(location);
        }
    }

    [Fact]
    public async Task TemporaryFileThatAnotherProgramKeepsOpen_DoesNotHideTheReason()
    {
        await using var open = new FileStream(_temporary, FileMode.Open, FileAccess.Read, FileShare.Read);

        var failure = await Should.ThrowAsync<IOException>(() => SwapInAsync(() => { }));

        failure.Message.ShouldBe("The swap failed.");
        (await File.ReadAllTextAsync(_target, Token)).ShouldBe("one\n");
    }

    private Task SwapInAsync(Action halfway, CancellationToken? cancellationToken = null) =>
        WorkingTreeFileWriter.SwapInAsync(
            _temporary,
            _target,
            () =>
            {
                if (!File.Exists(_target))
                {
                    throw new FileChangedOnDiskException("The target was deleted.");
                }
            },
            (_, _, _) =>
            {
                halfway();
                throw new IOException("The swap failed.");
            },
            cancellationToken ?? Token);

    /// <summary>The name stays, but nobody can open it, until the returned file is closed.</summary>
    private FileStream DeleteWhileOpen()
    {
        const FileShare All = FileShare.ReadWrite | FileShare.Delete;
        var open = new FileStream(_target, FileMode.Open, FileAccess.Read, All);
        using (new FileStream(_target, FileMode.Open, FileAccess.Read, All, bufferSize: 1, FileOptions.DeleteOnClose))
        {
        }

        File.Exists(_target).ShouldBeTrue();
        return open;
    }

    private async Task ShouldBeReplacedAsync()
    {
        _directory.EnumerateFiles().ShouldHaveSingleItem().Name.ShouldBe("target.txt");
        (await File.ReadAllTextAsync(_target, Token)).ShouldBe("two\n");
    }
}
