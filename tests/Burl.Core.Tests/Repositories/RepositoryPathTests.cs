using Burl.Core.Repositories;
using Burl.Testing;

namespace Burl.Core.Tests.Repositories;

public sealed class RepositoryPathTests
{
    [Theory]
    [InlineData("a.txt", "a.txt")]
    [InlineData("dir/sub/file name ž.txt", "dir/sub/file name ž.txt")]
    [InlineData(".gitignore", ".gitignore")]
    [InlineData(".github/workflows/ci.yml", ".github/workflows/ci.yml")]
    [InlineData("dir/.gitattributes", "dir/.gitattributes")]
    [InlineData("..hidden", "..hidden")]
    public void Validate_AcceptsPlainRelativePaths(string path, string expected) =>
        RepositoryPath.Validate(path).ShouldBe(expected);

    [Fact]
    public void Validate_ABackslashSeparatesDirectoriesOnlyOnWindows() =>
        RepositoryPath.Validate(@"dir\file.txt").ShouldBe(OperatingSystem.IsWindows() ? "dir/file.txt" : @"dir\file.txt");

    [Theory]
    [InlineData("dir", "dir")]
    [InlineData("dir/", "dir")]
    [InlineData("dir/sub/", "dir/sub")]
    public void ValidateDirectory_DropsTheSeparatorAtTheEnd(string path, string expected) =>
        RepositoryPath.ValidateDirectory(path).ShouldBe(expected);

    [Theory]
    [InlineData("/")]
    [InlineData("dir//")]
    [InlineData(".git/")]
    public void ValidateDirectory_RejectsWhatValidateRejects(string path) =>
        Should.Throw<InvalidRepositoryPathException>(() => RepositoryPath.ValidateDirectory(path));

    [Theory]
    [InlineData("")]
    [InlineData("../outside.txt")]
    [InlineData("dir/../../outside.txt")]
    [InlineData("dir/../a.txt")]
    [InlineData("./a.txt")]
    [InlineData("dir//a.txt")]
    [InlineData("dir/")]
    [InlineData("/etc/passwd")]
    [InlineData(".git/config")]
    [InlineData(".GIT/config")]
    [InlineData("sub/.git/config")]
    [InlineData(".git")]
    [InlineData(".git./config")]
    [InlineData(".git /config")]
    [InlineData("GIT~1/config")]
    [InlineData(".git::$INDEX_ALLOCATION/config")]
    [InlineData("sub/.git :stream")]
    [InlineData("a\0b")]
    [InlineData("a\nb")]
    public void Validate_RejectsPathsThatLeaveTheRepositoryOrEnterGit(string path) =>
        Should.Throw<InvalidRepositoryPathException>(() => RepositoryPath.Validate(path));

    [Fact]
    public void Validate_ALetterWithAColonNamesADriveOnlyOnWindows()
    {
        if (OperatingSystem.IsWindows())
        {
            Should.Throw<InvalidRepositoryPathException>(() => RepositoryPath.Validate("a:b.txt"));
        }
        else
        {
            RepositoryPath.Validate("a:b.txt").ShouldBe("a:b.txt");
        }
    }

    [Theory]
    [InlineData("C:/Windows/win.ini")]
    [InlineData(@"C:\Windows\win.ini")]
    [InlineData("c:relative.txt")]
    [InlineData(@"\\server\share\a.txt")]
    [InlineData(@"dir\..\..\outside.txt")]
    [InlineData(@"sub\.git\config")]
    public void Validate_RejectsWindowsPathsThatLeaveTheRepositoryOrEnterGit(string path)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Elsewhere a backslash is a character of a name.");
        Should.Throw<InvalidRepositoryPathException>(() => RepositoryPath.Validate(path));
    }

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

    [Theory]
    [InlineData("escape/inner")]
    [InlineData("escape/inner/deeper/..")]
    [InlineData("escape/../{outside}/inner")]
    public void ResolveInWorkingTree_RejectsADirectoryLinkThatLeadsOutsideThroughAnotherLink(string target)
    {
        using var repository = TestRepository.Create();
        var outside = Directory.CreateTempSubdirectory("burl-outside-");
        try
        {
            Directory.CreateDirectory(Path.Combine(outside.FullName, "inner", "deeper"));
            File.WriteAllText(Path.Combine(outside.FullName, "inner", "secret.txt"), "secret");
            Directory.CreateSymbolicLink(repository.FullPath("escape"), outside.FullName);
            Directory.CreateSymbolicLink(repository.FullPath("alias"), target.Replace("{outside}", outside.Name, StringComparison.Ordinal));

            Should.Throw<InvalidRepositoryPathException>(() => RepositoryPath.ResolveInWorkingTree(repository.Path, "alias/secret.txt"));
        }
        finally
        {
            outside.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(".git", "alias/config")]
    [InlineData("sub/../.git", "alias/config")]
    [InlineData(".git/hooks", "alias/pre-commit")]
    [InlineData(".", "alias/dir/config")]
    public void ResolveInWorkingTree_RejectsADirectoryLinkThatLeadsIntoTheGitDirectory(string target, string path)
    {
        using var repository = TestRepository.Create();
        repository.WriteFile("sub/a.txt", "a");
        Directory.CreateSymbolicLink(repository.FullPath("alias"), target);
        Directory.CreateSymbolicLink(repository.FullPath("dir"), ".git");

        Should.Throw<InvalidRepositoryPathException>(() => RepositoryPath.ResolveInWorkingTree(repository.Path, path));
    }

    [Fact]
    public void ResolveInWorkingTree_RejectsDirectoryLinksThatLeadInACircle()
    {
        using var repository = TestRepository.Create();
        Directory.CreateSymbolicLink(repository.FullPath("one"), "two");
        Directory.CreateSymbolicLink(repository.FullPath("two"), "one");

        Should.Throw<InvalidRepositoryPathException>(() => RepositoryPath.ResolveInWorkingTree(repository.Path, "one/a.txt"));
    }

    [Theory]
    [InlineData("real")]
    [InlineData("other/../real")]
    [InlineData("second")]
    public void ResolveInWorkingTree_FollowsDirectoryLinksThatStayInside(string target)
    {
        using var repository = TestRepository.Create();
        repository.WriteFile("real/a.txt", "a");
        repository.WriteFile("other/b.txt", "b");
        Directory.CreateSymbolicLink(repository.FullPath("second"), "real");
        Directory.CreateSymbolicLink(repository.FullPath("alias"), target);

        RepositoryPath.ResolveInWorkingTree(repository.Path, "alias/a.txt").ShouldBe(repository.FullPath("real/a.txt"));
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

    [Theory]
    [InlineData("nul", "nul")]
    [InlineData("a.", "a.")]
    [InlineData("a ", "a ")]
    [InlineData("dir./b.txt", @"dir.\b.txt")]
    public void ResolveInWorkingTree_NamesAFileThatWindowsWouldNameDifferently(string path, string expected)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows changes names.");
        using var repository = TestRepository.Create();

        RepositoryPath.ResolveInWorkingTree(repository.Path, path).ShouldBe(@"\\?\" + repository.Path + @"\" + expected);
    }

    [Theory]
    [InlineData("nul")]
    [InlineData("sub/aux.c")]
    [InlineData("com1.txt")]
    [InlineData("a.")]
    [InlineData("a ")]
    public void ResolveInWorkingTree_ReachesTheFileWithExactlyThatName(string path)
    {
        using var repository = TestRepository.Create();
        Directory.CreateDirectory(repository.FullPath("sub"));

        var resolved = RepositoryPath.ResolveInWorkingTree(repository.Path, path);
        File.WriteAllText(resolved, "text");
        // Path.GetRelativePath would change these names.
        var files = Directory.EnumerateFiles(repository.Path, "*", SearchOption.AllDirectories)
            .Select(file => file[(repository.Path.Length + 1)..].Replace('\\', '/'))
            .Where(file => !file.StartsWith(".git/", StringComparison.Ordinal))
            .ToList();
        File.Delete(resolved);

        files.ShouldBe([path]);
    }

    [Theory]
    [InlineData("null.txt")]
    [InlineData(".a")]
    [InlineData("a b/c.d")]
    public void ResolveInWorkingTree_LeavesOtherPathsAsTheyAre(string path)
    {
        using var repository = TestRepository.Create();

        RepositoryPath.ResolveInWorkingTree(repository.Path, path).ShouldBe(repository.FullPath(path));
    }
}
