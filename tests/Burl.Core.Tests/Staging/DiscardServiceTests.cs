using Burl.Core.Git;
using Burl.Core.Staging;
using Burl.Core.Storage;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Trust;
using Burl.Core.Writing;
using Burl.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Burl.Core.Tests.Staging;

public sealed class DiscardServiceTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly DirectoryInfo _state = Directory.CreateTempSubdirectory("burl-discarded-");
    private readonly FakeTimeProvider _time = new(DateTimeOffset.UtcNow);
    private readonly IRepositoryTrustStore _trust = Substitute.For<IRepositoryTrustStore>();
    private readonly RepositoryWriter _writer;

    public DiscardServiceTests()
    {
        _writer = Writers.Create(_trust);
        _repository.WriteFile(".gitignore", "*.log\n").WriteFile("a.txt", "a\n").WriteFile("b.txt", "b\n").WriteFile("dir/c.txt", "c\n");
        _repository.Commit("Initial");
    }

    public void Dispose()
    {
        _state.Delete(recursive: true);
        _repository.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private DiscardBackupStore Backups(long maxBytes = 1024 * 1024, long maxTotalBytes = 1024 * 1024) =>
        new(Options.Create(new DiscardBackupOptions { Directory = _state.FullName, MaxBytes = maxBytes, MaxTotalBytes = maxTotalBytes }), _time, NullLogger<DiscardBackupStore>.Instance);

    [Fact]
    public async Task DiscardAsync_SetsTrackedFilesBackToTheIndexAndDeletesUntrackedOnes()
    {
        _repository.WriteFile("a.txt", "staged\n");
        _repository.Git("add", "a.txt");
        _repository.WriteFile("a.txt", "staged and more\n").DeleteFile("b.txt").WriteFile("dir/new/deep.txt", "new\n").WriteFile("dir/debug.log", "ignored\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var result = await DiscardService.DiscardAsync(_writer, Backups(), context, ["a.txt", "b.txt", "dir/"], withoutBackup: false, Token);

        result.Paths.ShouldBe(["a.txt", "b.txt", "dir/new/deep.txt"], ignoreOrder: true);
        result.BackupId.ShouldNotBeNull();
        Status().ShouldBe(["M  a.txt"]);
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("staged\n");
        File.ReadAllText(_repository.FullPath("b.txt")).ShouldBe("b\n");
        Directory.Exists(_repository.FullPath("dir/new")).ShouldBeFalse();
        File.Exists(_repository.FullPath("dir/debug.log")).ShouldBeTrue();
    }

    [Fact]
    public async Task DiscardAsync_DeletesAFileThatIsNoLongerTracked()
    {
        _repository.Git("rm", "--quiet", "--cached", "a.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        Status().ShouldBe(["D  a.txt", "?? a.txt"]);

        var result = await DiscardService.DiscardAsync(_writer, Backups(), context, ["a.txt"], withoutBackup: false, Token);
        var discarded = Status();
        await DiscardService.UndoAsync(_writer, Backups(), context, result.BackupId.ShouldNotBeNull(), Token);

        result.Paths.ShouldBe(["a.txt"]);
        discarded.ShouldBe(["D  a.txt"]);
        Status().ShouldBe(["D  a.txt", "?? a.txt"]);
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("a\n");
    }

    [Theory]
    [InlineData("a.txt", " M a.txt")]
    [InlineData("new.txt", "?? new.txt")]
    public async Task DiscardAsync_BringsBackADeletedFileThatIsOnlyStaged(string file, string unstaged)
    {
        _repository.WriteFile(file, "only copy\n").Git("add", "--all");
        _repository.DeleteFile(file);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await DiscardService.DiscardAsync(_writer, Backups(), context, [file], withoutBackup: false, Token);
        await StagingService.UnstageAsync(_writer, context, [file], Token);

        File.ReadAllText(_repository.FullPath(file)).ShouldBe("only copy\n");
        _repository.Git("status", "--porcelain").ShouldBe(unstaged);
    }

    [Fact]
    public async Task DiscardAsync_ANameWithABackslashIsNotAPathInADirectory()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "A Windows file name has no backslash.");
        _repository.WriteFile("dir/c.txt", "mine\n");
        File.WriteAllText(_repository.Path + @"/dir\c.txt", "untracked\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var result = await DiscardService.DiscardAsync(_writer, Backups(), context, [@"dir\c.txt"], withoutBackup: false, Token);

        result.Paths.ShouldBe([@"dir\c.txt"]);
        File.Exists(_repository.Path + @"/dir\c.txt").ShouldBeFalse();
        File.ReadAllText(_repository.FullPath("dir/c.txt")).ShouldBe("mine\n");
    }

    [Fact]
    public async Task DiscardAsync_BringsBackTheOldNameOfARename()
    {
        File.Move(_repository.FullPath("dir/c.txt"), _repository.FullPath("dir/renamed.txt"));
        _repository.Git("add", "--intent-to-add", "dir/renamed.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var before = Status();
        var backups = Backups();

        var result = await DiscardService.DiscardAsync(_writer, backups, context, ["dir/renamed.txt", "dir/c.txt"], withoutBackup: false, Token);

        before.ShouldBe([" R dir/c.txt -> dir/renamed.txt"]);
        result.Paths.ShouldBe(["dir/c.txt", "dir/renamed.txt"]);
        Status().ShouldBeEmpty();
        File.ReadAllText(_repository.FullPath("dir/c.txt")).ShouldBe("c\n");

        await DiscardService.UndoAsync(_writer, backups, context, result.BackupId!, Token);

        Status().ShouldBe([" D dir/c.txt", "?? dir/renamed.txt"]);
        File.ReadAllText(_repository.FullPath("dir/renamed.txt")).ShouldBe("c\n");
    }

    [Fact]
    public async Task DiscardAsync_DeletesAFileThatIsOnlyMarkedForAdding()
    {
        _repository.WriteFile("new.txt", "new\n");
        _repository.Git("add", "--intent-to-add", "new.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        Status().ShouldBe([" A new.txt"]);
        var backups = Backups();

        var result = await DiscardService.DiscardAsync(_writer, backups, context, ["new.txt"], withoutBackup: false, Token);

        Status().ShouldBeEmpty();
        File.Exists(_repository.FullPath("new.txt")).ShouldBeFalse();

        await DiscardService.UndoAsync(_writer, backups, context, result.BackupId!, Token);

        File.ReadAllText(_repository.FullPath("new.txt")).ShouldBe("new\n");
        Status().ShouldBe(["?? new.txt"]);
    }

    [Fact]
    public async Task DiscardAsync_KeepsTheStagedDeletionOfAFileMarkedForAdding()
    {
        _repository.Git("rm", "--quiet", "--cached", "a.txt");
        _repository.WriteFile("a.txt", "mine\n").Git("add", "--intent-to-add", "a.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        Status().ShouldBe(["DA a.txt"]);
        var backups = Backups();

        var result = await DiscardService.DiscardAsync(_writer, backups, context, ["a.txt"], withoutBackup: false, Token);

        Status().ShouldBe(["D  a.txt"]);

        await DiscardService.UndoAsync(_writer, backups, context, result.BackupId!, Token);

        Status().ShouldBe(["D  a.txt", "?? a.txt"]);
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("mine\n");
    }

    [Theory]
    [InlineData("new/file.txt", " D new/file.txt")]
    [InlineData("a.txt", "DD a.txt")]
    public async Task DiscardAsync_TakesTheMarkOffAFileThatWasDeletedSince(string path, string status)
    {
        _repository.Git("rm", "--quiet", "--cached", "a.txt");
        _repository.WriteFile("new/file.txt", "new\n").Git("add", "--intent-to-add", path);
        _repository.DeleteFile("a.txt").DeleteFile("new/file.txt");
        Directory.Delete(_repository.FullPath("new"));
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        Status().ShouldContain(status);

        var result = await DiscardService.DiscardAsync(_writer, Backups(), context, [path], withoutBackup: false, Token);

        result.BackupId.ShouldBeNull();
        result.Paths.ShouldBe([path]);
        Status().ShouldBe(["D  a.txt"]);
        File.Exists(_repository.FullPath(path)).ShouldBeFalse();
    }

    [Fact]
    public async Task DiscardAsync_BringsBackADeletedEmptyFile()
    {
        _repository.WriteFile("committed.txt", "").Git("add", "committed.txt");
        _repository.Commit("Empty");
        _repository.WriteFile("staged.txt", "").Git("add", "staged.txt");
        _repository.DeleteFile("committed.txt").DeleteFile("staged.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        Status().ShouldBe([" D committed.txt", "AD staged.txt"]);

        await DiscardService.DiscardAsync(_writer, Backups(), context, ["committed.txt", "staged.txt"], withoutBackup: false, Token);

        Status().ShouldBe(["A  staged.txt"]);
        File.Exists(_repository.FullPath("committed.txt")).ShouldBeTrue();
        File.Exists(_repository.FullPath("staged.txt")).ShouldBeTrue();
    }

    [Fact]
    public async Task UndoAsync_PutsEveryFileBackAsItWas()
    {
        _repository.WriteFile("a.txt", "mine\n").DeleteFile("b.txt").WriteFile("new/one.txt", "1\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var before = Status();
        var backups = Backups();
        var result = await DiscardService.DiscardAsync(_writer, backups, context, ["a.txt", "b.txt", "new/"], withoutBackup: false, Token);

        await DiscardService.UndoAsync(_writer, backups, context, result.BackupId!, Token);

        Status().ShouldBe(before);
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("mine\n");
        File.ReadAllText(_repository.FullPath("new/one.txt")).ShouldBe("1\n");
        File.Exists(_repository.FullPath("b.txt")).ShouldBeFalse();
        await Should.ThrowAsync<DiscardBackupNotFoundException>(() => DiscardService.UndoAsync(_writer, backups, context, result.BackupId!, Token));
    }

    /// <summary>
    /// git on Windows compares only the size and the whole seconds of the time, like <c>core.checkStat=minimal</c>. A file
    /// that is changed and discarded in the same second came back with the time that git had just noted for its own version.
    /// </summary>
    [Fact]
    public async Task UndoAsync_GivesAFileATimeThatShowsGitTheChange()
    {
        var saved = new DateTime(2026, 3, 1, 12, 0, 0, DateTimeKind.Utc);
        _repository.Git("config", "core.checkStat", "minimal");
        _repository.WriteFile("a.txt", "m\n");
        File.SetLastWriteTimeUtc(_repository.FullPath("a.txt"), saved);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var backups = Backups();
        var result = await DiscardService.DiscardAsync(_writer, backups, context, ["a.txt"], withoutBackup: false, Token);
        File.SetLastWriteTimeUtc(_repository.FullPath("a.txt"), saved);
        Status().ShouldBeEmpty();

        await DiscardService.UndoAsync(_writer, backups, context, result.BackupId!, Token);

        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("m\n");
        Status().ShouldBe([" M a.txt"]);
    }

    /// <summary>
    /// The clock says what the replaced file has: it was set back, or a file server has its own. The index was written
    /// later, so git does not compare the contents.
    /// </summary>
    [Fact]
    public async Task UndoAsync_NeverGivesAFileTheTimeOfTheOneItReplaces()
    {
        _repository.Git("config", "core.checkStat", "minimal");
        _repository.WriteFile("a.txt", "m\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var backups = Backups();
        var result = await DiscardService.DiscardAsync(_writer, backups, context, ["a.txt"], withoutBackup: false, Token);
        File.SetLastWriteTimeUtc(_repository.FullPath("a.txt"), _time.GetUtcNow().UtcDateTime);
        Status().ShouldBeEmpty();
        File.SetLastWriteTimeUtc(_repository.FullPath(".git/index"), _time.GetUtcNow().UtcDateTime.AddMinutes(1));

        await DiscardService.UndoAsync(_writer, backups, context, result.BackupId!, Token);

        Status().ShouldBe([" M a.txt"]);
    }

    [Fact]
    public async Task UndoAsync_KeepsThePermissionsOfAnUntrackedScript()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        _repository.WriteFile("run.sh", "#!/bin/sh\n");
        File.SetUnixFileMode(_repository.FullPath("run.sh"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var backups = Backups();
        var result = await DiscardService.DiscardAsync(_writer, backups, context, ["run.sh"], withoutBackup: false, Token);

        await DiscardService.UndoAsync(_writer, backups, context, result.BackupId!, Token);

        File.GetUnixFileMode(_repository.FullPath("run.sh")).HasFlag(UnixFileMode.UserExecute).ShouldBeTrue();
    }

    [Fact]
    public async Task AReadOnlyFileIsDiscardedPutBackAndItsCopyRemoved()
    {
        _repository.WriteFile("new/locked.txt", "mine\n").WriteFile("b.txt", "mine\n");
        File.SetAttributes(_repository.FullPath("new/locked.txt"), FileAttributes.ReadOnly);
        File.SetAttributes(_repository.FullPath("b.txt"), FileAttributes.ReadOnly);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var backups = Backups();

        var result = await DiscardService.DiscardAsync(_writer, backups, context, ["new/locked.txt", "b.txt"], withoutBackup: false, Token);
        Status().ShouldBeEmpty();
        await DiscardService.UndoAsync(_writer, backups, context, result.BackupId!, Token);

        Status().ShouldBe([" M b.txt", "?? new/locked.txt"], ignoreOrder: true);
        File.ReadAllText(_repository.FullPath("new/locked.txt")).ShouldBe("mine\n");
        new FileInfo(_repository.FullPath("new/locked.txt")).IsReadOnly.ShouldBeTrue();
        _state.GetDirectories().ShouldBeEmpty();
        File.SetAttributes(_repository.FullPath("new/locked.txt"), FileAttributes.Normal);
        File.SetAttributes(_repository.FullPath("b.txt"), FileAttributes.Normal);
    }

    [Fact]
    public async Task AnUntrackedLinkToADirectoryIsDiscardedAndPutBack()
    {
        Directory.CreateSymbolicLink(_repository.FullPath("link"), "dir");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var backups = Backups();

        var result = await DiscardService.DiscardAsync(_writer, backups, context, ["link"], withoutBackup: false, Token);
        Status().ShouldBeEmpty();
        File.Exists(_repository.FullPath("dir/c.txt")).ShouldBeTrue();
        await DiscardService.UndoAsync(_writer, backups, context, result.BackupId!, Token);

        new DirectoryInfo(_repository.FullPath("link")).LinkTarget.ShouldBe("dir");
        File.ReadAllText(_repository.FullPath("link/c.txt")).ShouldBe("c\n");
    }

    [Fact]
    public async Task DiscardAsync_ADirectoryThatCannotBeRemovedStays()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        _repository.WriteFile("kept/inner/new.txt", "new\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        using var held = HeldFile.Hold(_repository.FullPath("kept/inner"));

        var result = await DiscardService.DiscardAsync(_writer, Backups(), context, ["kept/inner/new.txt"], withoutBackup: false, Token);

        result.Paths.ShouldBe(["kept/inner/new.txt"]);
        File.Exists(_repository.FullPath("kept/inner/new.txt")).ShouldBeFalse();
        Directory.Exists(_repository.FullPath("kept/inner")).ShouldBeTrue();
    }

    [Theory]
    [InlineData("nul")]
    [InlineData("sub/a.txt.")]
    public async Task AFileThatWindowsWouldNameDifferentlyIsDiscardedAndPutBack(string path)
    {
        var location = OperatingSystem.IsWindows()
            ? @"\\?\" + _repository.Path + @"\" + path.Replace('/', '\\')
            : _repository.FullPath(path);
        _repository.WriteFile("sub/a.txt", "neighbour\n");
        _repository.Commit("Neighbour");
        await File.WriteAllTextAsync(location, "odd\n", Token);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var backups = Backups();

        var result = await DiscardService.DiscardAsync(_writer, backups, context, [path], withoutBackup: false, Token);

        File.Exists(location).ShouldBeFalse();
        File.ReadAllText(_repository.FullPath("sub/a.txt")).ShouldBe("neighbour\n");

        await DiscardService.UndoAsync(_writer, backups, context, result.BackupId!, Token);

        File.ReadAllText(location).ShouldBe("odd\n");
        File.Delete(location);
    }

    [Theory]
    [InlineData("dir")]
    [InlineData("dir/")]
    [InlineData("dir/c.txt", "dir")]
    public async Task ADirectoryReplacedByAFileIsDiscardedAndPutBack(params string[] paths)
    {
        Directory.Delete(_repository.FullPath("dir"), recursive: true);
        _repository.WriteFile("dir", "a file now\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var before = Status();
        var backups = Backups();

        var result = await DiscardService.DiscardAsync(_writer, backups, context, paths, withoutBackup: false, Token);

        Status().ShouldBeEmpty();
        File.ReadAllText(_repository.FullPath("dir/c.txt")).ShouldBe("c\n");

        await DiscardService.UndoAsync(_writer, backups, context, result.BackupId!, Token);

        Status().ShouldBe(before);
        File.ReadAllText(_repository.FullPath("dir")).ShouldBe("a file now\n");
    }

    [Fact]
    public async Task AFileReplacedByADirectoryIsDiscardedAndPutBack()
    {
        _repository.DeleteFile("a.txt").WriteFile("a.txt/one.txt", "1\n").WriteFile("a.txt/deep/two.txt", "2\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var before = Status();
        var backups = Backups();

        var result = await DiscardService.DiscardAsync(_writer, backups, context, ["a.txt"], withoutBackup: false, Token);

        Status().ShouldBeEmpty();
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("a\n");

        await DiscardService.UndoAsync(_writer, backups, context, result.BackupId!, Token);

        Status().ShouldBe(before);
        File.ReadAllText(_repository.FullPath("a.txt/one.txt")).ShouldBe("1\n");
        File.ReadAllText(_repository.FullPath("a.txt/deep/two.txt")).ShouldBe("2\n");
    }

    [Fact]
    public async Task AFileReplacedByASymbolicLinkIsDiscardedAndPutBack()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows needs a privilege to create symbolic links.");
        _repository.DeleteFile("a.txt");
        File.CreateSymbolicLink(_repository.FullPath("a.txt"), "b.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var backups = Backups();

        var result = await DiscardService.DiscardAsync(_writer, backups, context, ["a.txt"], withoutBackup: false, Token);

        new FileInfo(_repository.FullPath("a.txt")).LinkTarget.ShouldBeNull();
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("a\n");

        await DiscardService.UndoAsync(_writer, backups, context, result.BackupId!, Token);

        new FileInfo(_repository.FullPath("a.txt")).LinkTarget.ShouldBe("b.txt");
        File.ReadAllText(_repository.FullPath("b.txt")).ShouldBe("b\n");
    }

    [Fact]
    public async Task ALinkReplacedByADirectoryIsDiscardedAndPutBackWithoutTouchingItsTarget()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows needs a privilege to create symbolic links.");
        File.CreateSymbolicLink(_repository.FullPath("link"), "dir");
        _repository.Commit("Link");
        File.Delete(_repository.FullPath("link"));
        _repository.WriteFile("link/c.txt", "a copy\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var before = Status();
        var backups = Backups();

        var result = await DiscardService.DiscardAsync(_writer, backups, context, ["link"], withoutBackup: false, Token);

        Status().ShouldBeEmpty();
        File.ReadAllText(_repository.FullPath("dir/c.txt")).ShouldBe("c\n");

        await DiscardService.UndoAsync(_writer, backups, context, result.BackupId!, Token);

        Status().ShouldBe(before);
        File.ReadAllText(_repository.FullPath("link/c.txt")).ShouldBe("a copy\n");
        File.ReadAllText(_repository.FullPath("dir/c.txt")).ShouldBe("c\n");
    }

    [Fact]
    public async Task DiscardAsync_RefusesToReplaceAFileThatIsNotDiscarded()
    {
        Directory.Delete(_repository.FullPath("dir"), recursive: true);
        _repository.WriteFile("dir", "a file now\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var refused = await Should.ThrowAsync<ArgumentException>(() =>
            DiscardService.DiscardAsync(_writer, Backups(), context, ["dir/c.txt"], withoutBackup: false, Token));

        refused.Message.ShouldContain("'dir' is in the place of 'dir/c.txt'");
        File.ReadAllText(_repository.FullPath("dir")).ShouldBe("a file now\n");
        _state.GetDirectories().ShouldBeEmpty();
    }

    [Fact]
    public async Task DiscardAsync_RefusesToReplaceADirectoryWithIgnoredFiles()
    {
        _repository.DeleteFile("a.txt").WriteFile("a.txt/new.txt", "new\n").WriteFile("a.txt/deep/debug.log", "ignored\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var refused = await Should.ThrowAsync<ArgumentException>(() =>
            DiscardService.DiscardAsync(_writer, Backups(), context, ["a.txt"], withoutBackup: false, Token));

        refused.Message.ShouldContain("a.txt/deep/debug.log");
        File.ReadAllText(_repository.FullPath("a.txt/deep/debug.log")).ShouldBe("ignored\n");
        File.ReadAllText(_repository.FullPath("a.txt/new.txt")).ShouldBe("new\n");
    }

    [Fact]
    public async Task DiscardAsync_RefusesALinkInThePlaceOfADirectory()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows needs a privilege to create symbolic links.");
        Directory.Move(_repository.FullPath("dir"), _repository.FullPath("moved"));
        File.CreateSymbolicLink(_repository.FullPath("dir"), "moved");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<ArgumentException>(() =>
            DiscardService.DiscardAsync(_writer, Backups(), context, ["dir", "moved"], withoutBackup: false, Token));

        new FileInfo(_repository.FullPath("dir")).LinkTarget.ShouldBe("moved");
        File.ReadAllText(_repository.FullPath("moved/c.txt")).ShouldBe("c\n");
    }

    /// <summary>The link does not change when git puts the file back in place of the folder that it leads to.</summary>
    [Fact]
    public async Task DiscardAsync_DeletesALinkToSomethingThatIsDiscardedToo()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows needs a privilege to create symbolic links.");
        _repository.DeleteFile("a.txt").WriteFile("a.txt/new.txt", "new\n");
        File.CreateSymbolicLink(_repository.FullPath("link"), "a.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var backups = Backups();

        var result = await DiscardService.DiscardAsync(_writer, backups, context, ["a.txt", "a.txt/new.txt", "link"], withoutBackup: false, Token);

        _repository.Git("status", "--porcelain").ShouldBeEmpty();
        await DiscardService.UndoAsync(_writer, backups, context, result.BackupId!, Token);
        File.ReadAllText(_repository.FullPath("a.txt/new.txt")).ShouldBe("new\n");
        new FileInfo(_repository.FullPath("link")).LinkTarget.ShouldBe("a.txt");
    }

    [Fact]
    public async Task UndoAsync_RefusesToReplaceFilesCreatedAfterTheDiscard()
    {
        Directory.Delete(_repository.FullPath("dir"), recursive: true);
        _repository.WriteFile("dir", "a file now\n").WriteFile("new/one.txt", "1\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var backups = Backups();
        var result = await DiscardService.DiscardAsync(_writer, backups, context, ["dir", "new"], withoutBackup: false, Token);
        _repository.WriteFile("dir/later.txt", "later\n").WriteFile("new", "later\n");

        var conflict = await Should.ThrowAsync<DiscardUndoConflictException>(() => DiscardService.UndoAsync(_writer, backups, context, result.BackupId!, Token));

        conflict.Paths.ShouldBe(["dir/later.txt", "new"], ignoreOrder: true);
        File.ReadAllText(_repository.FullPath("dir/c.txt")).ShouldBe("c\n");
        File.ReadAllText(_repository.FullPath("dir/later.txt")).ShouldBe("later\n");
        File.ReadAllText(_repository.FullPath("new")).ShouldBe("later\n");
    }

    [Fact]
    public async Task UndoAsync_RefusesWhenAFileChangedAfterTheDiscard()
    {
        _repository.WriteFile("a.txt", "mine\n").WriteFile("new.txt", "new\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var backups = Backups();
        var result = await DiscardService.DiscardAsync(_writer, backups, context, ["a.txt", "new.txt"], withoutBackup: false, Token);
        _repository.WriteFile("a.txt", "edited later\n");

        var conflict = await Should.ThrowAsync<DiscardUndoConflictException>(() => DiscardService.UndoAsync(_writer, backups, context, result.BackupId!, Token));

        conflict.Paths.ShouldBe(["a.txt"]);
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("edited later\n");
        File.Exists(_repository.FullPath("new.txt")).ShouldBeFalse();
    }

    [Fact]
    public async Task DiscardAsync_AFailedPostCheckoutHookDoesNotStopIt()
    {
        _repository.WriteHook("post-checkout", "#!/bin/sh\necho 'tool not found' >&2\nexit 2\n");
        _repository.WriteFile("a.txt", "mine\n").WriteFile("new.txt", "new\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        _trust.IsTrustedAsync(context.WorkingTree!, Arg.Any<CancellationToken>()).Returns(true);
        var backups = Backups();

        var failed = await Should.ThrowAsync<CheckoutHookFailedException>(() =>
            DiscardService.DiscardAsync(_writer, backups, context, ["a.txt", "new.txt"], withoutBackup: false, Token));

        failed.Output.ShouldBe("tool not found");
        Status().ShouldBeEmpty();
        var undoable = (await DiscardService.ListAsync(_writer, backups, context, Token)).ShouldHaveSingleItem();
        undoable.Paths.ShouldBe(["a.txt", "new.txt"], ignoreOrder: true);
        await DiscardService.UndoAsync(_writer, backups, context, undoable.BackupId, Token);
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("mine\n");
        File.ReadAllText(_repository.FullPath("new.txt")).ShouldBe("new\n");
    }

    [Fact]
    public async Task DiscardAsync_WhatWasDiscardedBeforeAFailureCanBeUndone()
    {
        _repository.WriteFile("a.txt", "mine\n").WriteFile("dir/c.txt", "mine too\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var backups = Backups();

        using (HeldFile.HoldOnceGitWrites(_repository, "a.txt", "dir/c.txt"))
        {
            (await Should.ThrowAsync<FilesNotWrittenException>(() =>
                DiscardService.DiscardAsync(Writers.CreateTrusting(), backups, context, ["a.txt", "dir/c.txt"], withoutBackup: false, Token))).IsDone.ShouldBeFalse();
        }

        _repository.Git("config", "--remove-section", "filter.hold");

        Status().ShouldBe([" M dir/c.txt"]);
        var undoable = (await DiscardService.ListAsync(_writer, backups, context, Token)).ShouldHaveSingleItem();
        undoable.Paths.ShouldBe(["a.txt"]);
        await DiscardService.UndoAsync(_writer, backups, context, undoable.BackupId, Token);
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("mine\n");
        File.ReadAllText(_repository.FullPath("dir/c.txt")).ShouldBe("mine too\n");
    }

    [Fact]
    public async Task DiscardAsync_AFailureThatChangedNothingLeavesNothingToUndo()
    {
        _repository.WriteFile("a.txt", "mine\n");
        File.WriteAllText(Path.Combine(_repository.GitDirectory, "index.lock"), string.Empty);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var backups = Backups();

        await Should.ThrowAsync<RepositoryLockedException>(() =>
            DiscardService.DiscardAsync(_writer, backups, context, ["a.txt"], withoutBackup: false, Token));

        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("mine\n");
        _state.EnumerateDirectories().ShouldBeEmpty();
    }

    [Fact]
    public async Task DiscardAsync_AFileWrittenWhileItIsCopiedStays()
    {
        _repository.WriteFile("a.txt", "mine\n").WriteFile("new.txt", "new\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var backups = new DiscardBackupStore(
            Options.Create(new DiscardBackupOptions { Directory = _state.FullName }),
            new WritingTimeProvider(() => _repository.WriteFile("a.txt", "written meanwhile\n")),
            NullLogger<DiscardBackupStore>.Instance);

        var changed = await Should.ThrowAsync<DiscardFilesChangedException>(() =>
            DiscardService.DiscardAsync(_writer, backups, context, ["a.txt", "new.txt"], withoutBackup: false, Token));

        changed.Paths.ShouldBe(["a.txt"]);
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("written meanwhile\n");
        File.ReadAllText(_repository.FullPath("new.txt")).ShouldBe("new\n");
        _state.EnumerateDirectories().ShouldBeEmpty();
    }

    [Fact]
    public async Task DiscardAsync_AFileWrittenBeforeItWouldBeDeletedStays()
    {
        _repository.WriteHook("post-checkout", "#!/bin/sh\necho 'written by a hook' > new.txt\n");
        _repository.WriteFile("a.txt", "mine\n").WriteFile("new.txt", "new\n").WriteFile("other.txt", "other\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        _trust.IsTrustedAsync(context.WorkingTree!, Arg.Any<CancellationToken>()).Returns(true);
        var backups = Backups();

        var changed = await Should.ThrowAsync<DiscardFilesChangedException>(() =>
            DiscardService.DiscardAsync(_writer, backups, context, ["a.txt", "new.txt", "other.txt"], withoutBackup: false, Token));

        changed.Paths.ShouldBe(["new.txt"]);
        File.ReadAllText(_repository.FullPath("new.txt")).ShouldBe("written by a hook\n");
        var undoable = (await DiscardService.ListAsync(_writer, backups, context, Token)).ShouldHaveSingleItem();
        undoable.Paths.ShouldBe(["a.txt", "other.txt"], ignoreOrder: true);
        await DiscardService.UndoAsync(_writer, backups, context, undoable.BackupId, Token);
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("mine\n");
        File.ReadAllText(_repository.FullPath("new.txt")).ShouldBe("written by a hook\n");
        File.ReadAllText(_repository.FullPath("other.txt")).ShouldBe("other\n");
    }

    [Fact]
    public async Task DiscardAsync_AFileThatCannotBeCopiedStaysAndLeavesNoBackup()
    {
        _repository.WriteFile("a.txt", "mine\n").WriteFile("dir/c.txt", "mine too\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        await using (new FileStream(_repository.FullPath("dir/c.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var failure = await Should.ThrowAsync<Exception>(() =>
                DiscardService.DiscardAsync(_writer, Backups(), context, ["a.txt", "dir/c.txt"], withoutBackup: false, Token));
            (OperatingSystem.IsWindows() ? failure is FilesHeldException : failure is IOException).ShouldBeTrue(failure.ToString());
        }

        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("mine\n");
        File.ReadAllText(_repository.FullPath("dir/c.txt")).ShouldBe("mine too\n");
        _state.EnumerateDirectories().ShouldBeEmpty();
    }

    /// <summary>The copy of the second file cannot be read, as one that cannot be written on a full disk.</summary>
    [Fact]
    public async Task UndoAsync_ChangesNothingUntilAllFilesAreReady()
    {
        _repository.WriteFile("a.txt", "mine\n").WriteFile("b.txt", "mine\n").WriteFile("new/one.txt", "1\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var backups = Backups();
        var result = await DiscardService.DiscardAsync(_writer, backups, context, ["a.txt", "b.txt", "new/"], withoutBackup: false, Token);
        var backup = await backups.ReadAsync(result.BackupId!, Token);
        var copy = backups.CopyOf(backup, backup.Files.Single(file => file.Path == "b.txt"));
        File.Move(copy, copy + ".away");

        await Should.ThrowAsync<IOException>(() => DiscardService.UndoAsync(_writer, backups, context, result.BackupId!, Token));

        Status().ShouldBeEmpty();
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("a\n");
        File.ReadAllText(_repository.FullPath("b.txt")).ShouldBe("b\n");
        Directory.GetFileSystemEntries(_repository.Path, ".burl-undo-*").ShouldBeEmpty();
        File.Move(copy + ".away", copy);
        await DiscardService.UndoAsync(_writer, backups, context, result.BackupId!, Token);
        Status().ShouldBe([" M a.txt", " M b.txt", "?? new/one.txt"], ignoreOrder: true);
        File.ReadAllText(_repository.FullPath("b.txt")).ShouldBe("mine\n");
    }

    [Fact]
    public async Task UndoAsync_ChangesNothingWhenAFileIsWrittenWhileTheCopiesAreMade()
    {
        _repository.WriteFile("a.txt", "mine\n").WriteFile("b.txt", "mine\n").WriteFile("new.txt", "new\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var backups = Backups();
        var result = await DiscardService.DiscardAsync(_writer, backups, context, ["a.txt", "b.txt", "new.txt"], withoutBackup: false, Token);
        var freeSpace = Substitute.For<IFreeSpace>();
        freeSpace.Below(Arg.Any<string>()).Returns(_ =>
        {
            _repository.WriteFile("b.txt", "written meanwhile\n");
            return long.MaxValue;
        });

        var conflict = await Should.ThrowAsync<DiscardUndoConflictException>(() =>
            DiscardService.UndoAsync(Writers.CreateTrusting(freeSpace: freeSpace), backups, context, result.BackupId!, Token));

        conflict.Paths.ShouldBe(["b.txt"]);
        Status().ShouldBe([" M b.txt"]);
        File.ReadAllText(_repository.FullPath("b.txt")).ShouldBe("written meanwhile\n");
        (await DiscardService.ListAsync(_writer, backups, context, Token)).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task UndoAsync_PutsADirectoryBackInThePlaceOfALink()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Creating links needs a permission on Windows.");
        File.CreateSymbolicLink(_repository.FullPath("link"), "dir");
        _repository.Commit("Link");
        File.Delete(_repository.FullPath("link"));
        _repository.WriteFile("link/c.txt", "mine\n").WriteFile("link/sub/new.txt", "new\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var backups = Backups();
        var before = Status();
        var result = await DiscardService.DiscardAsync(_writer, backups, context, ["link"], withoutBackup: false, Token);
        Status().ShouldBeEmpty();
        File.ReadAllText(_repository.FullPath("link/c.txt")).ShouldBe("c\n");

        await DiscardService.UndoAsync(_writer, backups, context, result.BackupId!, Token);

        Status().ShouldBe(before);
        File.ReadAllText(_repository.FullPath("dir/c.txt")).ShouldBe("c\n");
        File.ReadAllText(_repository.FullPath("link/c.txt")).ShouldBe("mine\n");
        File.ReadAllText(_repository.FullPath("link/sub/new.txt")).ShouldBe("new\n");
    }

    /// <summary>What is left of a discard when Burl is killed after git restored <c>a.txt</c> and Burl deleted <c>new.txt</c>.</summary>
    private async Task<DiscardBackupStore> InterruptAsync()
    {
        _repository.WriteFile("a.txt", "mine\n").WriteFile("b.txt", "mine\n").WriteFile("new.txt", "new\n");
        var backups = Backups();
        (string Path, DiscardKind Kind)[] files = [("a.txt", DiscardKind.Restored), ("b.txt", DiscardKind.Restored), ("new.txt", DiscardKind.Deleted)];
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        await backups.CreateAsync(context.WorkingTree!, DiscardCause.Discard, [.. files.Select(file => (file.Path, _repository.FullPath(file.Path), file.Kind))], Token);
        _repository.Git("restore", "a.txt");
        _repository.DeleteFile("new.txt");
        return backups;
    }

    [Fact]
    public async Task AnInterruptedDiscardIsListedWithItsFilesAndUndone()
    {
        var backups = await InterruptAsync();
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var interrupted = (await DiscardService.ListAsync(_writer, backups, context, Token)).ShouldHaveSingleItem();
        interrupted.Interrupted.ShouldBe(InterruptedStep.Discard);
        interrupted.Paths.ShouldBe(["a.txt", "new.txt"]);
        await DiscardService.UndoAsync(_writer, backups, context, interrupted.BackupId, Token);

        Status().ShouldBe([" M a.txt", " M b.txt", "?? new.txt"]);
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("mine\n");
        File.ReadAllText(_repository.FullPath("b.txt")).ShouldBe("mine\n");
        File.ReadAllText(_repository.FullPath("new.txt")).ShouldBe("new\n");
        (await DiscardService.ListAsync(_writer, backups, context, Token)).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("a.txt")]
    [InlineData("b.txt")]
    [InlineData("new.txt")]
    public async Task UndoAsync_ReplacesNoFileOfAnInterruptedDiscardWhoseContentGitDoesNotHave(string path)
    {
        var backups = await InterruptAsync();
        _repository.WriteFile(path, "written after the crash\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var before = Status();
        var id = (await DiscardService.ListAsync(_writer, backups, context, Token)).ShouldHaveSingleItem().BackupId;

        var conflict = await Should.ThrowAsync<DiscardUndoConflictException>(() => DiscardService.UndoAsync(_writer, backups, context, id, Token));

        conflict.Paths.ShouldBe([path]);
        Status().ShouldBe(before);
        File.ReadAllText(_repository.FullPath(path)).ShouldBe("written after the crash\n");
        (await DiscardService.ListAsync(_writer, backups, context, Token)).ShouldHaveSingleItem();
    }

    [Theory]
    [InlineData(ObjectDamage.Empty)]
    [InlineData(ObjectDamage.HalfZeros)]
    public async Task UndoAsync_ReplacesNoFileWhoseContentIsDamagedInGit(ObjectDamage damage)
    {
        var backups = await InterruptAsync();
        var written = string.Join('\n', Enumerable.Range(0, 5000));
        _repository.WriteFile("a.txt", written);
        _repository.DamageObject(_repository.Git("hash-object", "-w", "a.txt"), damage);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var id = (await DiscardService.ListAsync(_writer, backups, context, Token)).ShouldHaveSingleItem().BackupId;

        var conflict = await Should.ThrowAsync<DiscardUndoConflictException>(() => DiscardService.UndoAsync(_writer, backups, context, id, Token));

        conflict.Paths.ShouldBe(["a.txt"]);
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe(written);
    }

    [Fact]
    public async Task ListAsync_LeavesOutADiscardThatChangedNothingOrStillRuns()
    {
        var backups = await InterruptAsync();
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var whileWriting = await _writer.RunOnFilesAsync(context, token => DiscardService.ListAsync(_writer, backups, context, token), Token);
        whileWriting.ShouldBeEmpty();
        (await DiscardService.ListAsync(_writer, backups, context, Token)).ShouldHaveSingleItem();

        _repository.WriteFile("a.txt", "mine\n").WriteFile("new.txt", "new\n");
        (await DiscardService.ListAsync(_writer, backups, context, Token)).ShouldBeEmpty();
    }

    [Fact]
    public async Task ADiscardWhoseEndCannotBeRecordedCanBeUndone()
    {
        _repository.WriteFile("a.txt", "mine\n").WriteFile("new.txt", "new\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var backups = Backups();
        var freeSpace = Substitute.For<IFreeSpace>();
        freeSpace.Below(Arg.Any<string>()).Returns(_ =>
        {
            foreach (var backup in _state.GetDirectories())
            {
                backup.CreateSubdirectory("manifest.json.tmp");
            }

            return long.MaxValue;
        });

        await Should.ThrowAsync<UnauthorizedAccessException>(() =>
            DiscardService.DiscardAsync(Writers.CreateTrusting(freeSpace: freeSpace), backups, context, ["a.txt", "new.txt"], withoutBackup: false, Token));

        Status().ShouldBeEmpty();
        var interrupted = (await DiscardService.ListAsync(_writer, backups, context, Token)).ShouldHaveSingleItem();
        interrupted.Interrupted.ShouldBe(InterruptedStep.Discard);
        await DiscardService.UndoAsync(_writer, backups, context, interrupted.BackupId, Token);
        Status().ShouldBe([" M a.txt", "?? new.txt"]);
        _state.GetDirectories().ShouldBeEmpty();
    }

    [Fact]
    public async Task AnInterruptedUndoIsListedAndLeavesNothingBehindInTheEnd()
    {
        _repository.WriteFile("a.txt", "mine\n").WriteFile("b.txt", "mine\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var backups = Backups();
        var result = await DiscardService.DiscardAsync(_writer, backups, context, ["a.txt", "b.txt"], withoutBackup: false, Token);
        (await DiscardService.ListAsync(_writer, backups, context, Token)).ShouldHaveSingleItem().Interrupted.ShouldBeNull();
        var left = new ReturningFiles(backups, await backups.ReadAsync(result.BackupId!, Token), _repository.Path);
        await left.PrepareAsync((await backups.ReadAsync(result.BackupId!, Token)).Files, Token);
        _repository.WriteFile("a.txt", "mine\n").DeleteFile("b.txt");

        Status().ShouldBe([" M a.txt", " D b.txt"]);
        var interrupted = (await DiscardService.ListAsync(_writer, backups, context, Token)).ShouldHaveSingleItem();
        interrupted.Interrupted.ShouldBe(InterruptedStep.Undo);
        interrupted.Paths.ShouldBe(["b.txt"]);
        await DiscardService.UndoAsync(_writer, backups, context, interrupted.BackupId, Token);

        Status().ShouldBe([" M a.txt", " M b.txt"]);
        Directory.GetFileSystemEntries(_repository.Path, ".burl-undo-*").ShouldBeEmpty();
        (await DiscardService.ListAsync(_writer, backups, context, Token)).ShouldBeEmpty();
    }

    [Fact]
    public async Task UndoAsync_GoesOnWhereAnEarlierOneStopped()
    {
        _repository.DeleteFile("a.txt").WriteFile("a.txt/one.txt", "1\n").WriteFile("b.txt", "mine\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var backups = Backups();
        var before = Status();
        var result = await DiscardService.DiscardAsync(_writer, backups, context, ["a.txt", "b.txt"], withoutBackup: false, Token);
        Status().ShouldBeEmpty();
        _repository.DeleteFile("a.txt").WriteFile("a.txt/one.txt", "1\n");

        await DiscardService.UndoAsync(_writer, backups, context, result.BackupId!, Token);

        Status().ShouldBe(before);
        File.ReadAllText(_repository.FullPath("a.txt/one.txt")).ShouldBe("1\n");
        File.ReadAllText(_repository.FullPath("b.txt")).ShouldBe("mine\n");
    }

    [Fact]
    public async Task UndoAsync_LeavesFilesAloneThatAreBackAlready()
    {
        _repository.WriteFile("a.txt", "mine\n").WriteFile("dir/c.txt", "mine too\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var backups = Backups();
        var result = await DiscardService.DiscardAsync(_writer, backups, context, ["a.txt", "dir/c.txt"], withoutBackup: false, Token);
        _repository.WriteFile("a.txt", "mine\n");

        await DiscardService.UndoAsync(_writer, backups, context, result.BackupId!, Token);

        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("mine\n");
        File.ReadAllText(_repository.FullPath("dir/c.txt")).ShouldBe("mine too\n");
        (await DiscardService.ListAsync(_writer, backups, context, Token)).ShouldBeEmpty();
    }

    [Fact]
    public async Task DiscardAsync_RefusesFilesTooLargeToCopyUnlessTheUserAgreed()
    {
        _repository.WriteFile("big.bin", new byte[2048]);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var refused = await Should.ThrowAsync<DiscardBackupTooLargeException>(() =>
            DiscardService.DiscardAsync(_writer, Backups(maxBytes: 1024), context, ["big.bin"], withoutBackup: false, Token));
        refused.TotalBytes.ShouldBe(2048);
        File.Exists(_repository.FullPath("big.bin")).ShouldBeTrue();

        var result = await DiscardService.DiscardAsync(_writer, Backups(maxBytes: 1024), context, ["big.bin"], withoutBackup: true, Token);

        result.BackupId.ShouldBeNull();
        File.Exists(_repository.FullPath("big.bin")).ShouldBeFalse();
    }

    [Fact]
    public async Task DiscardAsync_RefusesANestedRepository()
    {
        using var nested = TestRepository.Create();
        nested.WriteFile("inner.txt", "inner\n");
        nested.Commit("Inner");
        Directory.Move(nested.Path, _repository.FullPath("nested"));
        Directory.CreateDirectory(nested.Path);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<ArgumentException>(() => DiscardService.DiscardAsync(_writer, Backups(), context, ["nested/"], withoutBackup: false, Token));

        File.Exists(_repository.FullPath("nested/inner.txt")).ShouldBeTrue();
    }

    [Fact]
    public async Task DiscardAsync_WithNothingToDiscardChangesNothing()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var result = await DiscardService.DiscardAsync(_writer, Backups(), context, ["a.txt"], withoutBackup: false, Token);

        result.BackupId.ShouldBeNull();
        result.Paths.ShouldBeEmpty();
        _state.GetDirectories().ShouldBeEmpty();
    }

    [Fact]
    public async Task Backups_AreRemovedAfterTheRetention()
    {
        _repository.WriteFile("a.txt", "mine\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var backups = Backups();
        var first = await DiscardService.DiscardAsync(_writer, backups, context, ["a.txt"], withoutBackup: false, Token);
        _time.Advance(TimeSpan.FromDays(8));
        _repository.WriteFile("b.txt", "mine\n");

        await DiscardService.DiscardAsync(_writer, backups, context, ["b.txt"], withoutBackup: false, Token);

        await Should.ThrowAsync<DiscardBackupNotFoundException>(() => DiscardService.UndoAsync(_writer, backups, context, first.BackupId!, Token));
        _state.GetDirectories().ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Backups_TheOldestAreRemovedWhenAllTakeTooMuchSpace()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var backups = Backups(maxTotalBytes: 25_000);
        var discards = new List<string>();
        for (var i = 0; i < 3; i++)
        {
            _repository.WriteFile("a.txt", new string('x', 10_000));
            discards.Insert(0, (await DiscardService.DiscardAsync(_writer, backups, context, ["a.txt"], withoutBackup: false, Token)).BackupId!);
            _time.Advance(TimeSpan.FromMinutes(1));
        }

        (await DiscardService.ListAsync(_writer, backups, context, Token)).Select(discard => discard.BackupId).ShouldBe(discards[..2]);
    }

    [Fact]
    public async Task ABackupThatCannotBeRemovedDoesNotStopADiscard()
    {
        _repository.WriteFile("a.txt", "mine\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var backups = Backups();
        await DiscardService.DiscardAsync(_writer, backups, context, ["a.txt"], withoutBackup: false, Token);
        var copy = _state.GetDirectories().ShouldHaveSingleItem().EnumerateFiles().Single(file => file.Extension != ".json");
        using var held = HeldFile.Hold(copy.FullName);
        _time.Advance(TimeSpan.FromDays(8));
        _repository.WriteFile("b.txt", "mine\n");

        var result = await DiscardService.DiscardAsync(_writer, backups, context, ["b.txt"], withoutBackup: false, Token);

        result.BackupId.ShouldNotBeNull();
    }

    [Fact]
    public async Task Prune_RemovesBackupsAfterTheRetention()
    {
        _repository.WriteFile("a.txt", "mine\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var backups = Backups();
        await DiscardService.DiscardAsync(_writer, backups, context, ["a.txt"], withoutBackup: false, Token);

        backups.Prune();
        _state.GetDirectories().ShouldHaveSingleItem();
        _time.Advance(TimeSpan.FromDays(8));
        (await DiscardService.ListAsync(_writer, backups, context, Token)).ShouldBeEmpty();
        backups.Prune();

        _state.GetDirectories().ShouldBeEmpty();
    }

    [Fact]
    public async Task ListAsync_HasTheDiscardsOfTheWorkingTreeThatCanBeUndone()
    {
        using var other = TestRepository.Create();
        other.WriteFile("other.txt", "new\n");
        _repository.WriteFile("a.txt", "mine\n").WriteFile("new.txt", "new\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        await using var otherContext = await Infrastructure.Repositories.OpenAsync(other.Path);
        var backups = Backups();
        var first = await DiscardService.DiscardAsync(_writer, backups, context, ["a.txt"], withoutBackup: false, Token);
        var firstAt = _time.GetUtcNow();
        _time.Advance(TimeSpan.FromHours(1));
        var second = await DiscardService.DiscardAsync(_writer, backups, context, ["new.txt"], withoutBackup: false, Token);
        await DiscardService.DiscardAsync(_writer, backups, otherContext, ["other.txt"], withoutBackup: false, Token);
        _state.CreateSubdirectory("20260101T000000000-00000000");
        File.WriteAllText(Path.Combine(_state.CreateSubdirectory("20260101T000000000-00000001").FullName, "manifest.json"), "{");

        var list = await DiscardService.ListAsync(_writer, backups, context, Token);

        list.Select(discard => discard.BackupId).ShouldBe([second.BackupId!, first.BackupId!]);
        list[1].Paths.ShouldBe(["a.txt"]);
        list[1].Created.ShouldBe(firstAt);

        await DiscardService.UndoAsync(_writer, backups, context, second.BackupId!, Token);
        (await DiscardService.ListAsync(_writer, backups, context, Token)).ShouldHaveSingleItem().BackupId.ShouldBe(first.BackupId!);
    }

    [Theory]
    [InlineData("../../etc")]
    [InlineData("20260101T000000000-zzzzzzzz")]
    public async Task UndoAsync_RejectsUnknownIds(string id)
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<DiscardBackupNotFoundException>(() => DiscardService.UndoAsync(_writer, Backups(), context, id, Token));
    }

    private string[] Status() =>
        _repository.Git("status", "--porcelain", "--untracked-files=all").Split('\n', StringSplitOptions.RemoveEmptyEntries);
}
