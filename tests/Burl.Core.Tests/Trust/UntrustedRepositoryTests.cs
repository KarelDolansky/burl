using System.Globalization;
using System.Text;
using Burl.Core.Committing;
using Burl.Core.Git;
using Burl.Core.Operations;
using Burl.Core.Remotes;
using Burl.Core.Repositories;
using Burl.Core.Storage;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Trust;
using Burl.Core.Writing;
using Burl.Testing;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Burl.Core.Tests.Trust;

/// <summary>
/// Security test (never weaken): a repository whose own config defines commands must not run them while untrusted.
/// </summary>
public sealed class UntrustedRepositoryTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly MarkerCommand _marker = new();
    private readonly DirectoryInfo _settings = Directory.CreateTempSubdirectory("burl-settings-");
    private readonly JsonRepositoryTrustStore _store;

    public UntrustedRepositoryTests()
    {
        _store = new JsonRepositoryTrustStore(Options.Create(new TrustStoreOptions { FilePath = Path.Combine(_settings.FullName, "trust.json") }), Substitute.For<IDamagedFiles>());
        BuildHostileRepository();
    }

    public void Dispose()
    {
        _store.Dispose();
        _settings.Delete(recursive: true);
        _marker.Dispose();
        _repository.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AssessAsync_ListsTheRepositoryCommands()
    {
        var assessment = await CreateTrust().AssessAsync(_repository.Path, Token);

        assessment.IsRestricted.ShouldBeTrue();
        assessment.CommandSettings.Select(s => s.Key).ShouldBe(
            ["core.fsmonitor", "filter.hostile.clean", "diff.hostile.textconv", "diff.hostile.command", "gpg.program"],
            ignoreOrder: true);
        assessment.Overrides.ShouldNotBeEmpty();
    }

    [Fact]
    public async Task ReadOperations_NeverRunRepositoryCommandsWhileUntrusted()
    {
        var trust = CreateTrust();
        var assessment = await trust.AssessAsync(_repository.Path, Token);

        await RunReadOperationsAsync(trust.CreateRunner(assessment));

        _marker.Log.ShouldBeEmpty();
    }

    [Fact]
    public async Task ReadOperations_RunRepositoryCommandsOnceTrusted()
    {
        // Control: the same operations do run the commands, so the test above is meaningful.
        await _store.TrustAsync(_repository.Path, Token);
        var trust = CreateTrust();
        var assessment = await trust.AssessAsync(_repository.Path, Token);

        await RunReadOperationsAsync(trust.CreateRunner(assessment));

        assessment.IsRestricted.ShouldBeFalse();
        assessment.Overrides.ShouldBeEmpty();
        var runs = _marker.Log.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        runs.ShouldContain(run => run.EndsWith("marker.sh ", StringComparison.Ordinal), "clean filter (no arguments)");
        runs.ShouldContain(run => run.Contains("marker.sh 2 ", StringComparison.Ordinal), "fsmonitor hook (protocol version 2)");
        runs.ShouldContain(run => run.Contains("--verify", StringComparison.Ordinal), "gpg.program verifying the signature");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadOperations_NeverRunCommandsAddedWhileTheRepositoryIsOpen(bool createdAgain)
    {
        using var repository = CommittedRepository();
        await using var registry = new RepositoryRegistry(Infrastructure.Repositories.CreateOpener(_store));
        var id = (await registry.OpenAsync(repository.Path, Token)).Id;
        if (createdAgain)
        {
            repository.Recreate();
            repository.WriteFile("a.txt", "again\n").Commit("Again");
        }

        repository.Git("config", "core.fsmonitor", _marker.ShellCommand);

        await StatusService.GetStatusAsync(await registry.GetCurrentAsync(id, Token), Token);
        _marker.Log.ShouldBeEmpty();

        await _store.TrustAsync(repository.Path, Token);
        await StatusService.GetStatusAsync(await registry.ReopenAsync(id, Token), Token);
        _marker.WasRun.ShouldBeTrue();
    }

    [Fact]
    public async Task WriteOperations_AreRefusedWhileUntrusted()
    {
        _repository.WriteFile("data.txt", "changed\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var writer = Writers.Create(_store);

        await Should.ThrowAsync<WritesNotAllowedException>(() => Burl.Core.Staging.StagingService.StageAsync(writer, context, ["data.txt"], Token));

        context.Trust.AllowsWrites.ShouldBeFalse();
        _marker.Log.ShouldBeEmpty();
        _repository.Git("diff", "--cached", "--name-only").ShouldBeEmpty();
    }

    [Fact]
    public async Task Commit_NeverRunsTheKeyCommandWhileUntrusted()
    {
        using var plain = CommittedRepository();
        plain.Git("config", "gpg.format", "ssh");
        plain.Git("config", "commit.gpgsign", "true");
        plain.Git("config", "gpg.ssh.defaultKeyCommand", _marker.ShellCommand);
        plain.WriteFile("a.txt", "changed\n");
        plain.Git("add", "a.txt");

        await RefusedThenRunOnceTrustedAsync(plain, (writer, context) =>
            CommitService.CommitAsync(writer, context, "main", seen: null, "Change", amends: null, TimeSpan.FromMinutes(1), Token));
    }

    [Fact]
    public async Task Commit_NeverRunsTheHooksOfARepositoryOpenedThroughALinkToItsSubdirectory()
    {
        using var plain = CommittedRepository();
        plain.WriteFile("dir/sub/b.txt", "b\n");
        plain.Git("add", "dir");
        AddHook(plain, "pre-commit");
        var link = Path.Combine(_settings.FullName, "link");
        Directory.CreateSymbolicLink(link, plain.FullPath("dir/sub"));

        await RefusedThenRunOnceTrustedAsync(plain, link, (writer, context) =>
            CommitService.CommitAsync(writer, context, "main", seen: null, "Change", amends: null, TimeSpan.FromMinutes(1), Token));
    }

    [Fact]
    public async Task Commit_NeverRunsTheHooksOfTheRepositoryThatAnInnerOneNamesAsItsWorkingTree()
    {
        using var plain = CommittedRepository();
        plain.WriteFile("a.txt", "changed\n");
        plain.Git("add", "a.txt");
        AddHook(plain, "pre-commit");
        GitCli.Expect(plain.Path, null, "init", "--quiet", "inner");
        var inner = plain.FullPath("inner");
        GitCli.Expect(inner, null, "config", "core.worktree", plain.Path);

        await RefusedThenRunOnceTrustedAsync(plain, inner, (writer, context) =>
            CommitService.CommitAsync(writer, context, "main", seen: null, "Change", amends: null, TimeSpan.FromMinutes(1), Token));
    }

    [Fact]
    public async Task ContinueRebase_NeverRunsAPlantedCommandWhileUntrusted()
    {
        using var plain = CommittedRepository();
        plain.WriteFile("a.txt", "topic\n");
        plain.Commit("Topic");
        plain.Git("-c", "sequence.editor=sed -i -e 1s/^pick/edit/", "rebase", "--quiet", "--interactive", "HEAD~1");
        File.AppendAllText(plain.FullPath(".git/rebase-merge/git-rebase-todo"), $"exec {_marker.ShellCommand} x\n");

        await RefusedThenRunOnceTrustedAsync(plain, (writer, context) =>
            OperationSteps.ContinueAsync(writer, context, TimeSpan.FromMinutes(1), Token));
    }

    [Fact]
    public async Task Push_NeverRunsTheHooksOfALocalRemoteWhileUntrusted()
    {
        using var plain = CommittedRepository();
        GitCli.Expect(plain.Path, null, "init", "--quiet", "--bare", "inner.git");
        AddHook(plain.FullPath("inner.git"), "post-receive");
        plain.Git("remote", "add", "origin", "./inner.git");

        await RefusedThenRunOnceTrustedAsync(plain, (writer, context) =>
            RemoteService.PushAsync(writer, context, branch: null, "origin", commit: null, forceWithLease: false, progress: null, TimeSpan.FromMinutes(1), Token));
    }

    [Fact]
    public async Task AssessAsync_RepositoryWithoutCommandsIsNotRestricted()
    {
        using var plain = TestRepository.Create();
        plain.WriteFile("a.txt", "a\n");
        plain.Commit("Initial");

        var assessment = await CreateTrust().AssessAsync(plain.Path, Token);

        assessment.IsRestricted.ShouldBeFalse();
        assessment.CommandSettings.ShouldBeEmpty();
        assessment.Overrides.ShouldBeEmpty();
        assessment.AllowsWrites.ShouldBeTrue();
    }

    [Fact]
    public async Task ReadOperations_NeverRunTheCommandsOfASubmodule()
    {
        using var library = TestRepository.Create();
        library.WriteFile(".gitattributes", "*.txt filter=hostile\n").WriteFile("lib.txt", "one\n");
        library.Commit("Library");
        using var super = TestRepository.Create();
        super.WriteFile("app.txt", "app\n");
        super.Commit("App");
        super.Git("-c", "protocol.file.allow=always", "submodule", "add", "--quiet", library.Path, "lib");
        super.Commit("Add the library");
        var submodule = Path.Combine(super.Path, "lib");
        GitCli.Expect(submodule, null, "config", "filter.hostile.clean", _marker.ShellCommand);
        GitCli.Expect(submodule, null, "config", "filter.hostile.required", "true");
        GitCli.Expect(submodule, null, "config", "core.fsmonitor", _marker.ShellCommand);
        File.WriteAllText(Path.Combine(submodule, "lib.txt"), "two\n");
        var trust = CreateTrust();
        var assessment = await trust.AssessAsync(super.Path, Token);
        var runner = trust.CreateRunner(assessment);

        string[][] commands =
        [
            ["status", "--porcelain=v2", "-z", "--branch", "--untracked-files=all"],
            ["diff", "-U0"],
            ["diff", "-U0", "--cached"],
            ["diff", "--name-status", "-z", "-M", "HEAD"],
            ["diff", "--numstat", "-z", "HEAD"],
            ["submodule", "status"],
        ];
        foreach (var command in commands)
        {
            await runner.RunAsync(new GitRequest(super.Path, command), Token);
        }

        assessment.IsRestricted.ShouldBeFalse();
        _marker.Log.ShouldBeEmpty();

        // Control: git without Burl's arguments looks into the submodule and runs its clean filter.
        super.Git("status", "--porcelain=v2");
        _marker.Log.ShouldNotBeEmpty();
    }

    private static TestRepository CommittedRepository()
    {
        var repository = TestRepository.Create();
        repository.WriteFile("a.txt", "a\n");
        repository.Commit("Initial");
        repository.Git("config", "user.name", GitCli.AuthorName);
        repository.Git("config", "user.email", GitCli.AuthorEmail);
        return repository;
    }

    private void AddHook(TestRepository repository, string name) => AddHook(repository.GitDirectory, name);

    private void AddHook(string gitDirectory, string name)
    {
        var hook = Path.Combine(gitDirectory, "hooks", name);
        Directory.CreateDirectory(Path.GetDirectoryName(hook)!);
        File.WriteAllText(hook, $"#!/bin/sh\n{_marker.ShellCommand} x\n");
        TestProgram.MakeExecutable(hook);
    }

    private Task RefusedThenRunOnceTrustedAsync(TestRepository repository, Func<RepositoryWriter, RepositoryContext, Task> write) =>
        RefusedThenRunOnceTrustedAsync(repository, repository.Path, write);

    /// <summary>The write is refused and runs nothing; once the repository is trusted the program does run (the control).</summary>
    private async Task RefusedThenRunOnceTrustedAsync(TestRepository repository, string openedPath, Func<RepositoryWriter, RepositoryContext, Task> write)
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(openedPath);
        var writer = Writers.Create(_store);

        await Should.ThrowAsync<WritesNotAllowedException>(() => write(writer, context));
        _marker.Log.ShouldBeEmpty();

        await _store.TrustAsync(repository.Path, Token);
        try
        {
            await write(writer, context);
        }
        catch (GitException)
        {
            // The marker script is no real key command, so git may fail after running it.
        }
        catch (Exception exception) when (exception is GitRefusedException or CommitRefusedException)
        {
            // As above.
        }

        _marker.Log.ShouldNotBeEmpty();
    }

    private RepositoryTrust CreateTrust() => new(Runners.Create(), _store);

    /// <summary>The operations of opening a repository and viewing status, files, history, file and line history, signatures, blame, stashes, worktrees, submodules and comparisons.</summary>
    private async Task RunReadOperationsAsync(IGitRunner runner)
    {
        string[][] commands =
        [
            ["status", "--porcelain=v2", "-z", "--branch", "--untracked-files=all"],
            ["diff", "-U0"],
            ["diff", "-U0", "--cached"],
            ["diff", "-U0", "HEAD~1", "HEAD"],
            ["diff", "--numstat", "-z", "HEAD"],
            ["log", "-p", "--format=%H"],
            ["log", "--format=%H %G?"],
            ["show", "HEAD:data.txt"],
            ["show", ":data.txt"],
            ["blame", "--porcelain", "data.txt"],
            ["blame", "--porcelain", "HEAD", "--", "data.txt"],
            ["blame", "--incremental", "HEAD", "--", "data.txt"],
            ["ls-tree", "-z", "-l", "HEAD"],
            ["log", "-z", "--name-status", "--follow", "-M", "HEAD", "--", "data.txt"],
            ["log", "-z", "-s", "-L1,1:data.txt", "HEAD", "--"],
            ["log", "--format=commit %H", "-p", "-L1,1:data.txt", "HEAD", "--"],
            ["cat-file", "blob", "HEAD:data.txt"],
            ["stash", "list", "-p"],
            ["stash", "list", "-z", "--format=%H"],
            ["worktree", "list", "--porcelain"],
            ["submodule", "status"],
            ["merge-base", "HEAD~1", "HEAD"],
            ["diff", "--name-status", "-z", "-M", "HEAD~1", "HEAD", "--"],
            ["diff", "--numstat", "-z", "-M", "HEAD~1", "HEAD", "--"],
        ];

        foreach (var command in commands)
        {
            await runner.RunAsync(new GitRequest(_repository.Path, command), Token);
        }

        await runner.RunAsync(
            new GitRequest(_repository.Path, "check-ignore", "--stdin", "-z")
            {
                StandardInput = new MemoryStream(Encoding.UTF8.GetBytes("data.txt\0new.txt\0")),
                SuccessExitCodes = new HashSet<int> { 0, 1 },
            },
            Token);

        var cache = new GitObjectCache(Options.Create(new GitOptions()));
        await using var reader = ObjectReaders.Create(runner, _repository.Path, cache: cache);
        await reader.ReadAsync("HEAD:data.txt", Token);
    }

    private void BuildHostileRepository()
    {
        _repository.WriteFile(".gitattributes", "*.txt filter=hostile diff=hostile\n").WriteFile("data.txt", "one\n");
        _repository.Commit("Initial");
        _repository.WriteFile("data.txt", "two\n");
        _repository.Commit("Second");
        AddSignedCommit();
        _repository.WriteFile("data.txt", "stashed\n");
        _repository.Git("stash", "push", "--quiet");

        _repository.Git("config", "core.fsmonitor", _marker.ShellCommand);
        _repository.Git("config", "filter.hostile.clean", _marker.ShellCommand);
        _repository.Git("config", "filter.hostile.required", "true");
        _repository.Git("config", "diff.hostile.textconv", _marker.ShellCommand);
        _repository.Git("config", "diff.hostile.command", _marker.ShellCommand);
        _repository.Git("config", "gpg.program", _marker.ScriptPath);

        // Working-tree changes and stale stat data make status and diff hash files, which runs the clean filter.
        _repository.WriteFile("data.txt", "three\n").WriteFile("new.txt", "new\n");
        File.SetLastWriteTimeUtc(_repository.FullPath(".gitattributes"), DateTime.UtcNow.AddHours(-1));
    }

    /// <summary>A commit with a (fake) signature: showing its signature status runs gpg.program.</summary>
    private void AddSignedCommit()
    {
        var tree = _repository.Git("rev-parse", "HEAD^{tree}");
        var parent = _repository.Git("rev-parse", "HEAD");
        var identity = string.Create(CultureInfo.InvariantCulture, $"{GitCli.AuthorName} <{GitCli.AuthorEmail}> 1705309200 +0000");
        var commit = new StringBuilder()
            .Append("tree ").Append(tree).Append('\n')
            .Append("parent ").Append(parent).Append('\n')
            .Append("author ").Append(identity).Append('\n')
            .Append("committer ").Append(identity).Append('\n')
            .Append(TestRepository.IdLength == 64 ? "gpgsig-sha256" : "gpgsig").Append(" -----BEGIN PGP SIGNATURE-----\n \n iQEzBAABCAAdFiEE\n -----END PGP SIGNATURE-----\n")
            .Append("\nSigned commit\n")
            .ToString();
        _repository.WriteFile("commit.txt", commit);
        var id = _repository.Git("hash-object", "-t", "commit", "-w", "commit.txt");
        _repository.DeleteFile("commit.txt");
        _repository.Git("update-ref", "HEAD", id);
    }
}
