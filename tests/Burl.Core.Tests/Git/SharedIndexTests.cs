using System.Buffers.Binary;
using System.Text;
using Burl.Core.Git;
using Burl.Testing;

namespace Burl.Core.Tests.Git;

/// <summary>
/// One working tree used by git on Windows and by git in WSL, which see different inodes, owners and change times of the
/// same files. With <c>core.checkStat=minimal</c> in the repository, neither reads all files after the other one.
/// </summary>
public sealed class SharedIndexTests : IDisposable
{
    private const uint OtherInode = 987_654;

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
        _repository.Git("config", "core.checkStat", "minimal");
    }

    private GitRequest Status => new(_repository.Path, "status", "--porcelain");

    private string IndexFile => Path.Combine(_repository.GitDirectory, "index");

    public void Dispose() => _repository.Dispose();

    [Fact]
    public void Read_OfAnIndexWrittenByTheOtherGit_DoesNotReadUnchangedFiles()
    {
        // Only reading the content can tell this file from the committed one.
        _repository.WriteFile("one.txt", "ONE\n");
        File.SetLastWriteTimeUtc(_repository.FullPath("one.txt"), LongAgo);
        WriteIndexAsTheOtherGit();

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
        WriteIndexAsTheOtherGit();
        var index = File.ReadAllBytes(IndexFile);

        Run(new GitRequest(_repository.Path, command) { Writes = true });

        Inodes()["one.txt"].ShouldBe(OtherInode);
        Inodes()["two.txt"].ShouldBe(OtherInode);
        _repository.Git("status", "--porcelain", "one.txt", "two.txt").ShouldBeEmpty();
        File.ReadAllBytes(IndexFile).ShouldNotBe(index);
    }

    [Fact]
    public void Read_OfAFileChangedInTheSecondTheIndexWasWritten_FindsTheChange()
    {
        WriteIndexAsTheOtherGit();
        File.SetLastWriteTimeUtc(IndexFile, LongAgo.AddMilliseconds(500));
        _repository.WriteFile("one.txt", "ONE\n");
        File.SetLastWriteTimeUtc(_repository.FullPath("one.txt"), LongAgo.AddMilliseconds(800));

        // Writes the index again, later than the change.
        _repository.Git("add", "--refresh", ".");

        Run(Status).ShouldBe(" M one.txt");
    }

    private string Run(GitRequest request) => _repository.Git(GitCommandLine.Arguments(request, OperatingSystem.IsWindows()));

    private Dictionary<string, uint> Inodes()
    {
        var index = File.ReadAllBytes(IndexFile);
        return Entries(index).ToDictionary(entry => entry.Name, entry => BinaryPrimitives.ReadUInt32BigEndian(index.AsSpan(entry.Offset + 20)));
    }

    /// <summary>
    /// Gives every entry of the index another change time, inode and owner. The checksum at the end stays: git compares
    /// it only in <c>git fsck</c>.
    /// </summary>
    private void WriteIndexAsTheOtherGit()
    {
        var index = File.ReadAllBytes(IndexFile);
        foreach (var (offset, _) in Entries(index))
        {
            BinaryPrimitives.WriteUInt32BigEndian(index.AsSpan(offset), 1_600_000_000);
            BinaryPrimitives.WriteUInt32BigEndian(index.AsSpan(offset + 20), OtherInode);
            BinaryPrimitives.WriteUInt32BigEndian(index.AsSpan(offset + 28), 1234);
        }

        File.WriteAllBytes(IndexFile, index);
    }

    /// <summary>The entries of an index of version 2: 62 bytes, the name, and 1 to 8 zero bytes up to a multiple of 8.</summary>
    private static IEnumerable<(int Offset, string Name)> Entries(byte[] index)
    {
        BinaryPrimitives.ReadUInt32BigEndian(index.AsSpan(4)).ShouldBe(2u);
        var count = BinaryPrimitives.ReadUInt32BigEndian(index.AsSpan(8));
        var offset = 12;
        for (var i = 0; i < count; i++)
        {
            var length = Array.IndexOf(index, (byte)0, offset + 62) - offset;
            yield return (offset, Encoding.UTF8.GetString(index, offset + 62, length - 62));
            offset += (length + 8) & ~7;
        }
    }
}
