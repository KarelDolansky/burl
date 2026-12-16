using System.Text;
using Burl.Core.Git;
using Burl.Core.Tests.Infrastructure;
using Burl.Testing;

namespace Burl.Core.Tests.Git;

/// <summary>Changes variables of the test process itself, so it runs alone.</summary>
[Collection(nameof(RunsAlone))]
public sealed class LocalGitRunnerEnvironmentTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly TestRepository _other = TestRepository.Create();
    private readonly List<string> _changedVariables = [];

    public void Dispose()
    {
        foreach (var variable in _changedVariables)
        {
            Environment.SetEnvironmentVariable(variable, null);
        }

        _repository.Dispose();
        _other.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task RunAsync_IgnoresInheritedRepositoryLocation()
    {
        _repository.WriteFile("a.txt", "a\n");
        var commit = _repository.Commit("In the requested repository");
        _other.WriteFile("b.txt", "b\n");
        _other.Commit("In another repository");
        SetVariable("GIT_DIR", _other.GitDirectory);
        SetVariable("GIT_WORK_TREE", _other.Path);
        SetVariable("GIT_INDEX_FILE", Path.Combine(_other.GitDirectory, "index"));

        var result = await Runners.Create().RunAsync(new GitRequest(_repository.Path, "rev-parse", "HEAD"), Token);

        Encoding.ASCII.GetString(result.StandardOutput.Span).TrimEnd('\n').ShouldBe(commit);
    }

    [Fact]
    public async Task Diff_NeverRunsAnInheritedExternalDiff()
    {
        using var marker = new MarkerCommand();
        _repository.WriteFile("a.txt", "one\n");
        _repository.Commit("Initial");
        _repository.WriteFile("a.txt", "two\n");
        SetVariable("GIT_EXTERNAL_DIFF", marker.ShellCommand);

        await Runners.Create().RunAsync(new GitRequest(_repository.Path, "diff"), Token);
        await Runners.Create().RunAsync(new GitRequest(_repository.Path, "log", "-p"), Token);

        marker.WasRun.ShouldBeFalse();

        // Control: plain git runs it, so the assertion above is meaningful.
        GitCli.Run(_repository.Path, new Dictionary<string, string> { ["GIT_EXTERNAL_DIFF"] = marker.ShellCommand }, "diff");
        marker.WasRun.ShouldBeTrue();
    }

    [Theory]
    [InlineData("GIT_GLOB_PATHSPECS")]
    [InlineData("GIT_NOGLOB_PATHSPECS")]
    [InlineData("GIT_ICASE_PATHSPECS")]
    public async Task RunAsync_IgnoresInheritedPathspecModes(string variable)
    {
        _repository.WriteFile("a.txt", "a\n");
        _repository.Commit("Initial");
        SetVariable(variable, "1");

        var result = await Runners.Create().RunAsync(new GitRequest(_repository.Path, "ls-files", "-z", "--", "A.TXT", "*.txt"), Token);

        result.StandardOutput.Length.ShouldBe(0);
    }

    [Fact]
    public async Task RunAsync_RepositoryOfAnotherUserIsReportedWithGitsCommand()
    {
        _repository.WriteFile("a.txt", "a\n");
        _repository.Commit("Initial");
        SetVariable("GIT_TEST_ASSUME_DIFFERENT_OWNER", "1");

        var failure = await Should.ThrowAsync<GitCommandFailedException>(() =>
            Runners.Create().RunAsync(new GitRequest(_repository.Path, "status", "--porcelain=v2", "-z"), Token));

        DubiousOwnershipException.TryCreate(failure, out var exception).ShouldBeTrue();
        exception.RepositoryPath.ShouldNotBeNullOrEmpty();
        exception.SafeDirectoryCommand.ShouldStartWith("git config --global --add safe.directory ");
        exception.Message.ShouldContain("dubious ownership");
        GitCli.Expect(_repository.Path, null, "config", "--list").ShouldNotContain("safe.directory");
    }

    [Fact]
    public void TryCreate_IgnoresOtherFailures() =>
        DubiousOwnershipException.TryCreate(new GitCommandFailedException("git status", 128, "fatal: not a git repository"), out _).ShouldBeFalse();

    private void SetVariable(string name, string value)
    {
        _changedVariables.Add(name);
        Environment.SetEnvironmentVariable(name, value);
    }
}
