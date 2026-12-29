using Burl.Core.Git;
using Burl.Testing;

namespace Burl.Core.Tests.Git;

/// <summary>
/// One working tree used by git on Windows and by git in WSL, which see different inodes, owners and change times of the
/// same files. With <c>core.checkStat=minimal</c> in the repository, neither reads all files after the other one.
/// </summary>
public sealed class SharedIndexTests : IDisposable
{
    private static readonly DateTime LongAgo = new(2024, 1, 15, 9, 0, 0, DateTimeKind.Utc);

    private readonly TestRepository _repository = TestRepository.Create();

    public SharedIndexTests()
    {
        _repository.WriteFile("changed.txt", "first\n").WriteFile("one.txt", "one\n").WriteFile("two.txt", "two\n");
        foreach (var name in new[] { "changed.txt", "one.txt", "two.txt" })
        {
            File.SetLastWriteTimeUtc(_repository.FullPath(name), LongAgo);
        }

        _repository.Commit("Initial");
        _repository.Git("branch", "other");
        _repository.WriteFile("main.txt", "main\n").Commit("Main");
        _repository.Git("config", "core.checkStat", "minimal");
    }

    private GitRequest Status => new(_repository.Path, "status", "--porcelain");

    private string IndexFile => ForeignIndex.PathOf(_repository);

    public void Dispose() => _repository.Dispose();

    [Fact]
    public void Read_OfAnIndexWrittenByTheOtherGit_DoesNotReadUnchangedFiles()
    {
        // Only reading the content can tell this file from the committed one.
        _repository.WriteFile("one.txt", "ONE\n");
        File.SetLastWriteTimeUtc(_repository.FullPath("one.txt"), LongAgo);
        ForeignIndex.Write(_repository);

        Run(Status).ShouldBeEmpty();
        _repository.Git("config", "core.checkStat", "default");
        Run(Status).ShouldBe(" M one.txt");
    }

    [Theory]
    [InlineData("commit", "--quiet", "--message", "Second")]
    [InlineData("switch", "--quiet", "other")]
    [InlineData("stash", "push", "--quiet")]
    [InlineData("reset", "--quiet")]
    public void Write_KeepsWhatTheOtherGitRecordedOfUnchangedFiles(params string[] command)
    {
        _repository.WriteFile("changed.txt", "second\n").Git("add", "changed.txt");
        ForeignIndex.Write(_repository);
        var index = File.ReadAllBytes(IndexFile);

        Run(new GitRequest(_repository.Path, command) { Writes = true });

        var inodes = ForeignIndex.Inodes(_repository);
        inodes["one.txt"].ShouldBe(ForeignIndex.Inode);
        inodes["two.txt"].ShouldBe(ForeignIndex.Inode);
        _repository.Git("status", "--porcelain", "one.txt", "two.txt").ShouldBeEmpty();
        File.ReadAllBytes(IndexFile).ShouldNotBe(index);
    }

    [Fact]
    public void Read_OfAFileChangedInTheSecondTheIndexWasWritten_FindsTheChange()
    {
        ForeignIndex.Write(_repository);
        File.SetLastWriteTimeUtc(IndexFile, LongAgo.AddMilliseconds(500));
        _repository.WriteFile("one.txt", "ONE\n");
        File.SetLastWriteTimeUtc(_repository.FullPath("one.txt"), LongAgo.AddMilliseconds(800));

        // Writes the index again, later than the change.
        _repository.Git("add", "--refresh", ".");

        Run(Status).ShouldBe(" M one.txt");
    }

    private string Run(GitRequest request) => _repository.Git(GitCommandLine.Arguments(request, OperatingSystem.IsWindows()));
}
