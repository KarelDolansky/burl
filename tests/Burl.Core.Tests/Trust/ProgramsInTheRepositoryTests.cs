using Burl.Core.Git;
using Burl.Core.Processes;
using Burl.Core.Ssh;
using Burl.Core.Tests.Infrastructure;
using Burl.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Burl.Core.Tests.Trust;

/// <summary>
/// Security test (never weaken): programs named like the ones Burl starts, in the current directory, never run.
/// </summary>
[Collection(nameof(RunsAlone))]
public sealed class ProgramsInTheRepositoryTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly string _marker;
    private readonly string _previousDirectory = Environment.CurrentDirectory;

    public ProgramsInTheRepositoryTests()
    {
        _repository.WriteFile("a.txt", "a\n");
        _repository.Commit("Initial");
        _marker = Path.Combine(Path.GetTempPath(), $"burl-marker-{Guid.NewGuid():N}");
        foreach (var name in (string[])["git", "ssh"])
        {
            TestProgram.Create(_repository.Path, name, $"echo {name} >> '{_marker}'\n");
        }

        Environment.CurrentDirectory = _repository.Path;
    }

    public void Dispose()
    {
        Environment.CurrentDirectory = _previousDirectory;
        File.Delete(_marker);
        _repository.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Git_ComesFromPath()
    {
        var result = await Runners.Create().RunAsync(new GitRequest(_repository.Path, "rev-parse", "HEAD"), Token);

        result.ExitCode.ShouldBe(0);
        File.Exists(_marker).ShouldBeFalse();
    }

    [Fact]
    public async Task Ssh_ComesFromPath()
    {
        // The reserved name never resolves, so ssh itself reports the failure.
        var options = Options.Create(new SshOptions { ShareConnections = false });
        var program = new SshProgram(options, new ExecutableLocator(new ProcessSystemEnvironment()));
        var runners = new SshGitRunners(
            program,
            options,
            Options.Create(new GitOptions()),
            new SshConnections(program, options, NullLogger<SshConnections>.Instance),
            NullLoggerFactory.Instance);
        var destination = new SshDestination(null, "burl.invalid", null);

        await Should.ThrowAsync<SshConnectionException>(() => runners.Create(destination).RunAsync(new GitRequest("/", "rev-parse", "HEAD"), Token));
        await Should.ThrowAsync<SshConnectionException>(() => runners.CreateFiles(destination).ExistingAsync(["/a"], Token));

        File.Exists(_marker).ShouldBeFalse();
    }

    [Theory]
    [InlineData("./git")]
    [InlineData("no-such-program")]
    public async Task Git_ThatIsNotOnPathIsReported(string program)
    {
        await Should.ThrowAsync<GitUnavailableException>(
            () => Runners.Create(new GitOptions { ExecutablePath = program }).RunAsync(new GitRequest(_repository.Path, "rev-parse", "HEAD"), Token));

        File.Exists(_marker).ShouldBeFalse();
    }
}
