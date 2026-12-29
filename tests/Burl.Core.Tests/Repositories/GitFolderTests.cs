using System.Diagnostics;
using Burl.Core.Repositories;
using Burl.Testing;

namespace Burl.Core.Tests.Repositories;

public sealed class GitFolderTests : IDisposable
{
    private const int IdLength = 40;

    private static readonly string Commit = new('c', IdLength);

    private readonly TestRepository _repository = TestRepository.Create();

    public void Dispose() => _repository.Dispose();

    /// <summary>A folder of the user can look like a bare repository, and git finds the repository around it.</summary>
    [Theory]
    [InlineData("fake")]
    [InlineData("fake/sub")]
    public async Task Find_TakesTheRepositoryAroundAFolderThatLooksLikeOne(string folder)
    {
        foreach (var directory in new[] { "objects", "refs", "sub" })
        {
            Directory.CreateDirectory(_repository.FullPath($"fake/{directory}"));
        }

        _repository.WriteFile("fake/config", string.Empty);

        GitFolder.Find(_repository.FullPath(folder)).ShouldNotBeNull().GitDirectory.ShouldBe(_repository.GitDirectory);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.FullPath(folder));
        context.IsBare.ShouldBeFalse();
    }

    [Theory]
    [InlineData("refs/heads/main", true)]
    [InlineData("refs/../refs/heads/main", false)]
    [InlineData("../secret", false)]
    [InlineData("secret", false)]
    public void ReadCommit_ReadsOnlyRefs(string name, bool isRead)
    {
        var folder = NestedWith($"ref: {name}\n");
        _repository.WriteFile("nested/.git/refs/heads/main", Commit + "\n").WriteFile("nested/.git/secret", Commit + "\n").WriteFile("nested/secret", Commit + "\n");

        folder.ReadCommit(IdLength).ShouldBe(isRead ? Commit : null);
    }

    /// <summary>An archive from elsewhere can have a pipe, which nobody ever writes to, or a link to a device without an end.</summary>
    [Fact]
    public async Task ReadCommit_WaitsForNoPipeAndNoDevice()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has neither in a folder.");
        var folder = NestedWith("ref: refs/heads/pipe\n");
        using (var mkfifo = Process.Start("mkfifo", [_repository.FullPath("nested/.git/refs/heads/pipe")]))
        {
            await mkfifo.WaitForExitAsync(TestContext.Current.CancellationToken);
            mkfifo.ExitCode.ShouldBe(0);
        }

        File.CreateSymbolicLink(_repository.FullPath("nested/.git/packed-refs"), "/dev/zero");

        var read = Task.Run(() => folder.ReadCommit(IdLength), TestContext.Current.CancellationToken);

        (await read.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken)).ShouldBeNull();
    }

    [Fact]
    public void Read_FollowsALink()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Links need a right that a user of Windows does not have.");
        var folder = NestedWith(string.Empty);
        _repository.WriteFile("nested/.git/refs/heads/main", Commit + "\n");
        File.Delete(Path.Combine(folder.GitDirectory, "HEAD"));
        File.CreateSymbolicLink(Path.Combine(folder.GitDirectory, "HEAD"), "refs/heads/main");

        GitFolder.Read(folder.GitDirectory, "HEAD").ShouldBe(Commit + "\n");
        GitFolder.Read(folder.GitDirectory, "missing").ShouldBeEmpty();
    }

    private GitFolder NestedWith(string head)
    {
        Directory.CreateDirectory(_repository.FullPath("nested/.git/refs/heads"));
        Directory.CreateDirectory(_repository.FullPath("nested/.git/objects"));
        _repository.WriteFile("nested/.git/HEAD", head);
        return GitFolder.Find(_repository.FullPath("nested")).ShouldNotBeNull();
    }
}
