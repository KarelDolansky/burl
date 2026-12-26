using Burl.Core.Repositories;
using Burl.Core.Tests.Infrastructure;
using Burl.Testing;

namespace Burl.Core.Tests.Repositories;

public sealed class RepositoryOpenerTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();

    public void Dispose() => _repository.Dispose();

    [Fact]
    public async Task OpenAsync_FromASubdirectoryOrFileFindsTheTopLevel()
    {
        _repository.WriteFile("dir/sub/a.txt", "a\n");
        _repository.Commit("Initial");

        await using var fromDirectory = await Infrastructure.Repositories.OpenAsync(_repository.FullPath("dir/sub"));
        await using var fromFile = await Infrastructure.Repositories.OpenAsync(_repository.FullPath("dir/sub/a.txt"));

        fromDirectory.WorkingTree.ShouldBe(Canonical(_repository.Path));
        fromFile.WorkingTree.ShouldBe(Canonical(_repository.Path));
        fromDirectory.GitDirectory.ShouldBe(Canonical(_repository.GitDirectory));
        fromDirectory.CommonDirectory.ShouldBe(Canonical(_repository.GitDirectory));
        fromDirectory.IsBare.ShouldBeFalse();
        fromDirectory.Trust.IsRestricted.ShouldBeFalse();
    }

    [Fact]
    public async Task OpenAsync_ThroughALinkFindsTheDirectoriesOfTheRepository()
    {
        _repository.WriteFile("dir/sub/a.txt", "a\n");
        _repository.Commit("Initial");
        var links = Directory.CreateTempSubdirectory("burl-links-");
        try
        {
            foreach (var target in (string[])[_repository.Path, _repository.FullPath("dir/sub")])
            {
                var link = Path.Combine(links.FullName, Guid.NewGuid().ToString("N"));
                Directory.CreateSymbolicLink(link, target);

                await using var context = await Infrastructure.Repositories.OpenAsync(link);

                context.WorkingTree.ShouldBe(Canonical(_repository.Path));
                context.GitDirectory.ShouldBe(Canonical(_repository.GitDirectory));
                context.CommonDirectory.ShouldBe(Canonical(_repository.GitDirectory));
            }
        }
        finally
        {
            links.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task OpenAsync_BareRepository()
    {
        _repository.WriteFile("a.txt", "a\n");
        _repository.Commit("Initial");
        var bare = Directory.CreateTempSubdirectory("burl-bare-");
        try
        {
            GitCli.Expect(bare.FullName, null, "clone", "--quiet", "--bare", _repository.Path, "repo.git");

            await using var context = await Infrastructure.Repositories.OpenAsync(Path.Combine(bare.FullName, "repo.git"));

            context.IsBare.ShouldBeTrue();
            context.WorkingTree.ShouldBeNull();
            context.CommandDirectory.ShouldBe(context.GitDirectory);
        }
        finally
        {
            foreach (var file in Directory.EnumerateFiles(bare.FullName, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            bare.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task OpenAsync_LinkedWorktreeSharesTheCommonDirectory()
    {
        _repository.WriteFile("a.txt", "a\n");
        _repository.Commit("Initial");
        var worktree = Path.Combine(Path.GetTempPath(), "burl-worktree-" + Guid.NewGuid().ToString("N"));
        _repository.Git("worktree", "add", "--quiet", worktree, "-b", "linked");
        try
        {
            await using var context = await Infrastructure.Repositories.OpenAsync(worktree);

            context.WorkingTree.ShouldBe(Canonical(worktree));
            context.CommonDirectory.ShouldBe(Canonical(_repository.GitDirectory));
            context.GitDirectory.ShouldNotBe(context.CommonDirectory);
        }
        finally
        {
            Directory.Delete(worktree, recursive: true);
        }
    }

    [Fact]
    public async Task OpenAsync_OutsideARepository()
    {
        var plain = Directory.CreateTempSubdirectory("burl-plain-");
        try
        {
            await Should.ThrowAsync<NotARepositoryException>(() => Infrastructure.Repositories.OpenAsync(plain.FullName));
            await Should.ThrowAsync<NotARepositoryException>(() => Infrastructure.Repositories.OpenAsync(Path.Combine(plain.FullName, "missing")));
        }
        finally
        {
            plain.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("\0\0\0\0")]
    [InlineData(null)]
    public async Task OpenAsync_WithADamagedHead_SaysHowToRepairIt(string? content)
    {
        _repository.WriteFile("a.txt", "a\n").Commit("One");
        _repository.Git("switch", "--create", "feat/topic");
        _repository.WriteFile("folder/b.txt", "b\n").Commit("Two");
        var head = Path.Combine(_repository.GitDirectory, "HEAD");
        var before = File.ReadAllText(head);
        Damage(head, content);
        _repository.TryGit("status").ExitCode.ShouldBe(128);

        var failure = await Should.ThrowAsync<NotARepositoryException>(() => Infrastructure.Repositories.OpenAsync(_repository.FullPath("folder")));

        failure.Message.ShouldContain($"'{before.Trim()}'");
        failure.Message.ShouldContain(head);
        File.WriteAllText(head, before);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
    }

    [Fact]
    public async Task OpenAsync_WithADamagedHead_DoesNotOpenTheRepositoryAround()
    {
        _repository.WriteFile("a.txt", "a\n").Commit("One");
        var inner = _repository.FullPath("inner");
        _repository.Git("init", "--quiet", inner);
        Damage(Path.Combine(inner, ".git", "HEAD"), string.Empty);
        GitCli.Expect(inner, null, ["rev-parse", "--show-prefix"]).ShouldBe("inner/");

        var failure = await Should.ThrowAsync<NotARepositoryException>(() => Infrastructure.Repositories.OpenAsync(inner));

        failure.Message.ShouldContain(inner);
    }

    [Fact]
    public async Task OpenAsync_OfALinkedWorktreeWithADamagedHead_SaysHowToRepairIt()
    {
        _repository.WriteFile("a.txt", "a\n").Commit("One");
        var worktree = Path.Combine(_repository.GitDirectory, "linked");
        _repository.Git("worktree", "add", "-b", "side", worktree);
        Damage(Path.Combine(_repository.GitDirectory, "worktrees", "linked", "HEAD"), string.Empty);

        var failure = await Should.ThrowAsync<NotARepositoryException>(() => Infrastructure.Repositories.OpenAsync(worktree));

        failure.Message.ShouldContain("ref: refs/heads/");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
    }

    [Fact]
    public async Task OpenAsync_WithAHeadThatIsASymbolicLinkToAPackedBranch_Opens()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Symbolic links need a privilege on Windows.");
        _repository.WriteFile("a.txt", "a\n").Commit("One");
        _repository.Git("pack-refs", "--all");
        var head = Path.Combine(_repository.GitDirectory, "HEAD");
        Assert.SkipUnless(File.ReadAllText(head).Trim() == "ref: refs/heads/main", "The format of the refs keeps HEAD elsewhere.");
        File.Delete(head);
        File.CreateSymbolicLink(head, "refs/heads/main");
        File.Exists(Path.Combine(_repository.GitDirectory, "refs", "heads", "main")).ShouldBeFalse();
        Assert.SkipWhen(_repository.TryGit("status").ExitCode != 0, "This version of git does not read such a HEAD.");

        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        context.WorkingTree.ShouldNotBeNull();
    }

    private static void Damage(string file, string? content)
    {
        if (content is null)
        {
            File.Delete(file);
        }
        else
        {
            File.WriteAllText(file, content);
        }
    }

    /// <summary>git reports resolved paths (temp directories can be links, for example on macOS).</summary>
    private static string Canonical(string path)
    {
        var full = Path.GetFullPath(path);
        var info = new DirectoryInfo(full);
        return Path.TrimEndingDirectorySeparator(info.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? full);
    }
}
