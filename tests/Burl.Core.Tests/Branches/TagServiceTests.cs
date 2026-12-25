using Burl.Core.Branches;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Trust;
using Burl.Core.Writing;
using Burl.Testing;
using NSubstitute;

namespace Burl.Core.Tests.Branches;

public sealed class TagServiceTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly string _commit;

    public TagServiceTests()
    {
        _repository.WriteFile("a.txt", "a\n");
        _commit = _repository.Commit("First");
        _repository.WriteFile("a.txt", "b\n");
        _repository.Commit("Second");
        _repository.Git("config", "user.name", "Alice Example");
        _repository.Git("config", "user.email", "alice@example.com");
    }

    public void Dispose() => _repository.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static RepositoryWriter Writer => Writers.Create();

    [Fact]
    public async Task CreateAsync_MakesAPlainOrAnAnnotatedTag()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await TagService.CreateAsync(Writer, context, "plain", _commit, message: "  ", Token);
        await TagService.CreateAsync(Writer, context, "release/1.0", _commit, "Version 1.0 – naïve\n\n#1 stays", Token);

        _repository.Git("cat-file", "-t", "refs/tags/plain").ShouldBe("commit");
        _repository.Git("rev-parse", "refs/tags/plain").ShouldBe(_commit);
        _repository.Git("cat-file", "-t", "refs/tags/release/1.0").ShouldBe("tag");
        _repository.Git("rev-parse", "refs/tags/release/1.0^{commit}").ShouldBe(_commit);
        _repository.Git("for-each-ref", "--format=%(contents)%(taggeremail)", "refs/tags/release/1.0").ShouldBe("Version 1.0 – naïve\n\n#1 stays\n<alice@example.com>");
    }

    [Fact]
    public async Task CreateAsync_RefusesATakenNameAWrongNameAndAnUnknownCommit()
    {
        _repository.Git("tag", "v1");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await Should.ThrowAsync<GitRefusedException>(() => TagService.CreateAsync(Writer, context, "v1", _commit, null, Token))).Output.ShouldContain("already exists");
        (await Should.ThrowAsync<ArgumentException>(() => TagService.CreateAsync(Writer, context, "a b", _commit, null, Token))).Message.ShouldContain("tag name");
        await Should.ThrowAsync<ArgumentException>(() => TagService.CreateAsync(Writer, context, "-d", _commit, null, Token));
        await Should.ThrowAsync<ArgumentException>(() => TagService.CreateAsync(Writer, context, "v2", new string('1', 40), null, Token));

        _repository.Git("tag", "--list").ShouldBe("v1");
    }

    [Fact]
    public async Task DeleteAsync_DeletesOnlyTheTag()
    {
        _repository.Git("tag", "main", _commit);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await TagService.DeleteAsync(Writer, context, "main", _commit, Token);

        _repository.Git("tag", "--list").ShouldBeEmpty();
        _repository.TryGit("rev-parse", "--verify", "--quiet", "refs/heads/main").ExitCode.ShouldBe(0);
        await Should.ThrowAsync<ArgumentException>(() => TagService.DeleteAsync(Writer, context, "main", _commit, Token));
    }

    [Fact]
    public async Task DeleteAsync_KeepsATagThatPointsAtAnotherCommitNow()
    {
        _repository.Git("tag", "--annotate", "--message", "First", "v1", _commit);
        var later = _repository.WriteFile("later.txt", "later\n").Commit("Later");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        _repository.Git("tag", "--annotate", "--force", "--message", "Moved", "v1", later);

        await Should.ThrowAsync<TagMovedException>(() => TagService.DeleteAsync(Writer, context, "v1", _commit, Token));
        _repository.Git("rev-parse", "v1^{commit}").ShouldBe(later);

        await TagService.DeleteAsync(Writer, context, "v1", later, Token);
        _repository.Git("tag", "--list").ShouldBeEmpty();
    }
}
