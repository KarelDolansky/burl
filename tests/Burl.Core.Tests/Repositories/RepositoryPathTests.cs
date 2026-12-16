using Burl.Core.Repositories;
using Burl.Testing;

namespace Burl.Core.Tests.Repositories;

public sealed class RepositoryPathTests
{
    [Theory]
    [InlineData("a.txt", "a.txt")]
    [InlineData("dir/sub/file name ž.txt", "dir/sub/file name ž.txt")]
    [InlineData(@"dir\file.txt", "dir/file.txt")]
    [InlineData(".gitignore", ".gitignore")]
    [InlineData(".github/workflows/ci.yml", ".github/workflows/ci.yml")]
    [InlineData("dir/.gitattributes", "dir/.gitattributes")]
    [InlineData("..hidden", "..hidden")]
    public void Validate_AcceptsPlainRelativePaths(string path, string expected) =>
        RepositoryPath.Validate(path).ShouldBe(expected);

    [Theory]
    [InlineData("")]
    [InlineData("../outside.txt")]
    [InlineData("dir/../../outside.txt")]
    [InlineData("dir/../a.txt")]
    [InlineData("./a.txt")]
    [InlineData("dir//a.txt")]
    [InlineData("dir/")]
    [InlineData("/etc/passwd")]
    [InlineData(@"\\server\share\a.txt")]
    [InlineData("C:/Windows/win.ini")]
    [InlineData(@"C:\Windows\win.ini")]
    [InlineData("c:relative.txt")]
    [InlineData(".git/config")]
    [InlineData(".GIT/config")]
    [InlineData("sub/.git/config")]
    [InlineData(".git")]
    [InlineData(".git./config")]
    [InlineData(".git /config")]
    [InlineData("GIT~1/config")]
    [InlineData("a\0b")]
    [InlineData("a\nb")]
    public void Validate_RejectsPathsThatLeaveTheRepositoryOrEnterGit(string path) =>
        Should.Throw<InvalidRepositoryPathException>(() => RepositoryPath.Validate(path));

    [Fact]
    public void ResolveInWorkingTree_RejectsADirectoryLinkThatLeadsOutside()
    {
        using var repository = TestRepository.Create();
        var outside = Directory.CreateTempSubdirectory("burl-outside-");
        try
        {
            File.WriteAllText(Path.Combine(outside.FullName, "secret.txt"), "secret");
            Directory.CreateSymbolicLink(repository.FullPath("escape"), outside.FullName);

            Should.Throw<InvalidRepositoryPathException>(() => RepositoryPath.ResolveInWorkingTree(repository.Path, "escape/secret.txt"));
        }
        finally
        {
            outside.Delete(recursive: true);
        }
    }

    [Fact]
    public void ResolveInWorkingTree_FollowsADirectoryLinkInsideTheWorkingTree()
    {
        using var repository = TestRepository.Create();
        repository.WriteFile("real/a.txt", "a");
        Directory.CreateSymbolicLink(repository.FullPath("alias"), repository.FullPath("real"));

        var resolved = RepositoryPath.ResolveInWorkingTree(repository.Path, "alias/a.txt");

        File.ReadAllText(resolved).ShouldBe("a");
    }
}
