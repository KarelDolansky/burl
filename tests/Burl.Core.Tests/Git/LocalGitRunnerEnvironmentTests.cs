using System.Text;
using Burl.Core.Git;
using Burl.Core.Tests.Infrastructure;
using Burl.Testing;

namespace Burl.Core.Tests.Git;

[CollectionDefinition(nameof(SerialProcessEnvironment), DisableParallelization = true)]
public sealed class SerialProcessEnvironment;

/// <summary>Changes variables of the test process itself, so it runs alone.</summary>
[Collection(nameof(SerialProcessEnvironment))]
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

    private void SetVariable(string name, string value)
    {
        _changedVariables.Add(name);
        Environment.SetEnvironmentVariable(name, value);
    }
}
