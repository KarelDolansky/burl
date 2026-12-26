using Burl.Core.Committing;
using Burl.Core.Git;
using Burl.Core.Operations;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Trust;
using Burl.Core.Writing;
using Burl.Testing;
using NSubstitute;

namespace Burl.Core.Tests.Committing;

public sealed class CommitServiceTests : IDisposable
{
    private static readonly TimeSpan HookTimeout = TimeSpan.FromMinutes(1);
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly IRepositoryTrustStore _store = Substitute.For<IRepositoryTrustStore>();
    private readonly string _initial;

    public CommitServiceTests()
    {
        _repository.WriteFile("a.txt", "a\n");
        _initial = _repository.Commit("Initial");
        _repository.Git("config", "user.name", "Alice Example");
        _repository.Git("config", "user.email", "alice@example.com");
    }

    public void Dispose() => _repository.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private RepositoryWriter Writer => Writers.Create(_store);

    [Fact]
    public async Task CommitAsync_CommitsTheIndexWithTheMessageAsWritten()
    {
        _repository.WriteFile("a.txt", "staged\n");
        _repository.Git("add", "a.txt");
        _repository.WriteFile("a.txt", "not staged\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        const string message = "\n  Fix the parser – naïve\n\n#42 stays, it is not a comment\n\n\n";

        var result = await CommitService.CommitAsync(Writer, context, "main", seen: null, message, amends: null, HookTimeout, Token);

        result.Id.ShouldBe(_repository.Git("rev-parse", "HEAD"));
        result.Summary.ShouldBe("  Fix the parser – naïve");
        _repository.Git("log", "-1", "--format=%B").ShouldBe("  Fix the parser – naïve\n\n#42 stays, it is not a comment");
        _repository.Git("rev-parse", "HEAD~1").ShouldBe(_initial);
        _repository.Git("status", "--porcelain").ShouldBe(" M a.txt");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CommitAsync_SaysWhyTheCommitCouldNotBeSigned(bool amend)
    {
        _repository.WriteFile("a.txt", "staged\n");
        _repository.Git("add", "a.txt");
        _repository.SignWithAMissingProgram();
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var refused = await Should.ThrowAsync<CommitRefusedException>(() =>
            CommitService.CommitAsync(Writers.CreateTrusting(), context, "main", seen: null, "Fix", amend ? _initial : null, HookTimeout, Token));

        SigningFailure.IsIn(refused.Output).ShouldBeTrue(refused.Output);
        _repository.Git("rev-parse", "HEAD").ShouldBe(_initial);
        _repository.Git("status", "--porcelain").ShouldBe("M  a.txt");
    }

    [Fact]
    public async Task CommitAsync_DoesNotWaitForThePassphraseOfASigningKey()
    {
        Assert.SkipUnless(InstalledGit.Version >= new GitVersion(2, 34, 0), "Older git signs only with gpg.");
        _repository.WriteFile("a.txt", "staged\n");
        _repository.Git("add", "a.txt");
        var key = _repository.FullPath(".git/key");
        TestProgram.Expect(_repository.Path, "ssh-keygen", "-q", "-t", "ed25519", "-N", "a passphrase", "-f", key);
        _repository.Git("config", "gpg.format", "ssh");
        _repository.Git("config", "user.signingKey", key + ".pub");
        _repository.Git("config", "commit.gpgSign", "true");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var refused = await Should.ThrowAsync<CommitRefusedException>(() =>
            CommitService.CommitAsync(Writers.CreateTrusting(), context, "main", seen: null, "Fix", amends: null, HookTimeout, Token));

        SigningFailure.IsIn(refused.Output).ShouldBeTrue(refused.Output);
    }

    [Fact]
    public async Task CommitAsync_NamesTheFilesStillInConflict()
    {
        _repository.WriteFile("a.txt", "stashed\n");
        _repository.Git("stash", "push", "--quiet");
        _repository.WriteFile("a.txt", "main\n");
        var head = _repository.Commit("Main");
        _repository.TryGit("stash", "pop").ExitCode.ShouldBe(1);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var unresolved = await Should.ThrowAsync<ConflictsUnresolvedException>(() =>
            CommitService.CommitAsync(Writer, context, "main", seen: null, "Fix", amends: null, HookTimeout, Token));

        unresolved.Paths.ShouldBe(["a.txt"]);
        _repository.Git("rev-parse", "HEAD").ShouldBe(head);
    }

    [Fact]
    public async Task CommitAsync_WithAmendReplacesTheLastCommit()
    {
        _repository.WriteFile("b.txt", "b\n");
        var second = _repository.Commit("Second");
        _repository.WriteFile("c.txt", "c\n");
        _repository.Git("add", "c.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var result = await CommitService.CommitAsync(Writer, context, "main", seen: null, "Second, with c", amends: second, HookTimeout, Token);

        result.Id.ShouldNotBe(second);
        _repository.Git("rev-parse", "HEAD~1").ShouldBe(_initial);
        _repository.Git("show", "--name-only", "--format=%s", "HEAD").ShouldBe("Second, with c\n\nb.txt\nc.txt");
    }

    [Fact]
    public async Task CommitAsync_AmendsOnlyTheCommitTheUserSaw()
    {
        _repository.WriteFile("b.txt", "b\n");
        var second = _repository.Commit("Second");
        _repository.WriteFile("c.txt", "c\n");
        _repository.Git("add", "c.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<HeadMovedException>(() =>
            CommitService.CommitAsync(Writer, context, "main", seen: null, "Initial, with c", amends: _initial, HookTimeout, Token));

        _repository.Git("rev-parse", "HEAD").ShouldBe(second);
        _repository.Git("status", "--porcelain").ShouldBe("A  c.txt");
    }

    [Theory]
    [InlineData("<alice@example.com> 1700000000 +0000", "empty ident name")]
    [InlineData("Alice Example alice@example.com 1700000000 +0000", "malformed author line")]
    public async Task CommitAsync_SaysWhyACommitCannotBeAmended(string identity, string reason)
    {
        var odd = _repository.WriteCommitBy(identity);
        _repository.Git("reset", "--quiet", odd);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var refused = await Should.ThrowAsync<CommitRefusedException>(() =>
            CommitService.CommitAsync(Writer, context, "main", seen: null, "Fix", amends: odd, HookTimeout, Token));

        refused.Output.ShouldContain(reason);
        _repository.Git("rev-parse", "HEAD").ShouldBe(odd);
    }

    [Fact]
    public async Task CommitAsync_WithNothingStagedIsRefusedWithGitsReason()
    {
        _repository.WriteFile("a.txt", "not staged\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var refused = await Should.ThrowAsync<CommitRefusedException>(() =>
            CommitService.CommitAsync(Writer, context, "main", seen: null, "Nothing", amends: null, HookTimeout, Token));

        refused.Output.ShouldContain("no changes added to commit");
        _repository.Git("rev-parse", "HEAD").ShouldBe(_initial);
    }

    [Fact]
    public async Task CommitAsync_RunsTheHooksOfATrustedRepositoryAndReportsTheirOutput()
    {
        var marker = Path.Combine(_repository.Path, "..", Path.GetFileName(_repository.Path) + "-hook-ran");
        _repository.WriteHook("pre-commit", $"#!/bin/sh\ntouch '{marker.Replace('\\', '/')}'\necho 'tests failed' >&2\nexit 1\n");
        _store.IsTrustedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(true);
        _repository.WriteFile("a.txt", "staged\n");
        _repository.Git("add", "a.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var refused = await Should.ThrowAsync<CommitRefusedException>(() =>
            CommitService.CommitAsync(Writer, context, "main", seen: null, "Blocked", amends: null, HookTimeout, Token));

        refused.Output.ShouldBe("tests failed");
        File.Exists(marker).ShouldBeTrue();
        File.Delete(marker);
        _repository.Git("rev-parse", "HEAD").ShouldBe(_initial);
    }

    [Fact]
    public async Task CommitAsync_IsRefusedInAnUntrustedRepositoryWithAHook()
    {
        _repository.WriteHook("commit-msg", "#!/bin/sh\nexit 0\n");
        _repository.WriteFile("a.txt", "staged\n");
        _repository.Git("add", "a.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<WritesNotAllowedException>(() =>
            CommitService.CommitAsync(Writer, context, "main", seen: null, "Blocked", amends: null, HookTimeout, Token));

        _repository.Git("rev-parse", "HEAD").ShouldBe(_initial);
    }

    [Fact]
    public async Task CommitAsync_ReportsAMissingIdentity()
    {
        _repository.Git("config", "--unset", "user.name");
        _repository.Git("config", "--unset", "user.email");
        _repository.Git("config", "user.useConfigOnly", "true");
        _repository.WriteFile("a.txt", "staged\n");
        _repository.Git("add", "a.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<IdentityMissingException>(() =>
            CommitService.CommitAsync(Writer, context, "main", seen: null, "Who", amends: null, HookTimeout, Token));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \n\t\n")]
    public async Task CommitAsync_RejectsAnEmptyMessage(string message)
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<ArgumentException>(() =>
            CommitService.CommitAsync(Writer, context, "main", seen: null, message, amends: null, HookTimeout, Token));
    }
}
