using Burl.Core.Committing;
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

    private RepositoryWriter Writer => new(new RepositoryTrust(Runners.Create(), _store));

    [Fact]
    public async Task CommitAsync_CommitsTheIndexWithTheMessageAsWritten()
    {
        _repository.WriteFile("a.txt", "staged\n");
        _repository.Git("add", "a.txt");
        _repository.WriteFile("a.txt", "not staged\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        const string message = "\n  Fix the parser – naïve\n\n#42 stays, it is not a comment\n\n\n";

        var result = await CommitService.CommitAsync(Writer, context, message, amend: false, HookTimeout, Token);

        result.Id.ShouldBe(_repository.Git("rev-parse", "HEAD"));
        result.Summary.ShouldBe("  Fix the parser – naïve");
        _repository.Git("log", "-1", "--format=%B").ShouldBe("  Fix the parser – naïve\n\n#42 stays, it is not a comment");
        _repository.Git("rev-parse", "HEAD~1").ShouldBe(_initial);
        _repository.Git("status", "--porcelain").ShouldBe(" M a.txt");
    }

    [Fact]
    public async Task CommitAsync_WithAmendReplacesTheLastCommit()
    {
        _repository.WriteFile("b.txt", "b\n");
        var second = _repository.Commit("Second");
        _repository.WriteFile("c.txt", "c\n");
        _repository.Git("add", "c.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var result = await CommitService.CommitAsync(Writer, context, "Second, with c", amend: true, HookTimeout, Token);

        result.Id.ShouldNotBe(second);
        _repository.Git("rev-parse", "HEAD~1").ShouldBe(_initial);
        _repository.Git("show", "--name-only", "--format=%s", "HEAD").ShouldBe("Second, with c\n\nb.txt\nc.txt");
    }

    [Fact]
    public async Task CommitAsync_WithNothingStagedIsRefusedWithGitsReason()
    {
        _repository.WriteFile("a.txt", "not staged\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var refused = await Should.ThrowAsync<CommitRefusedException>(() =>
            CommitService.CommitAsync(Writer, context, "Nothing", amend: false, HookTimeout, Token));

        refused.Output.ShouldContain("no changes added to commit");
        _repository.Git("rev-parse", "HEAD").ShouldBe(_initial);
    }

    [Fact]
    public async Task CommitAsync_RunsTheHooksOfATrustedRepositoryAndReportsTheirOutput()
    {
        var marker = Path.Combine(_repository.Path, "..", Path.GetFileName(_repository.Path) + "-hook-ran");
        WriteHook("pre-commit", $"#!/bin/sh\ntouch '{marker.Replace('\\', '/')}'\necho 'tests failed' >&2\nexit 1\n");
        _store.IsTrustedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(true);
        _repository.WriteFile("a.txt", "staged\n");
        _repository.Git("add", "a.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var refused = await Should.ThrowAsync<CommitRefusedException>(() =>
            CommitService.CommitAsync(Writer, context, "Blocked", amend: false, HookTimeout, Token));

        refused.Output.ShouldBe("tests failed");
        File.Exists(marker).ShouldBeTrue();
        File.Delete(marker);
        _repository.Git("rev-parse", "HEAD").ShouldBe(_initial);
    }

    [Fact]
    public async Task CommitAsync_IsRefusedInAnUntrustedRepositoryWithAHook()
    {
        WriteHook("commit-msg", "#!/bin/sh\nexit 0\n");
        _repository.WriteFile("a.txt", "staged\n");
        _repository.Git("add", "a.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<WritesNotAllowedException>(() =>
            CommitService.CommitAsync(Writer, context, "Blocked", amend: false, HookTimeout, Token));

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
            CommitService.CommitAsync(Writer, context, "Who", amend: false, HookTimeout, Token));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \n\t\n")]
    public async Task CommitAsync_RejectsAnEmptyMessage(string message)
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<ArgumentException>(() =>
            CommitService.CommitAsync(Writer, context, message, amend: false, HookTimeout, Token));
    }

    private void WriteHook(string name, string script)
    {
        var hook = Path.Combine(_repository.GitDirectory, "hooks", name);
        Directory.CreateDirectory(Path.GetDirectoryName(hook)!);
        File.WriteAllText(hook, script.ReplaceLineEndings("\n"));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
}
