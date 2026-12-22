using Burl.Core.Processes;
using Burl.Host.Editor;
using Burl.Host.GitHub;
using Burl.Host.Tests.Editor;
using Burl.Testing;

namespace Burl.Host.Tests.GitHub;

public sealed class ToolRunnerTests : IDisposable
{
    private readonly EditorTestFiles _files = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _files.Dispose();

    [Fact]
    public async Task Standard_input_reaches_the_program_and_its_output_comes_back()
    {
        var runner = new ToolRunner(new ExecutableLocator(new ProcessSystemEnvironment()));

        var result = await runner.RunAsync("sort", [], "pear\napple\n", Ct);

        result.ExitCode.ShouldBe(0);
        result.Output.ReplaceLineEndings("\n").ShouldBe("apple\npear\n");
    }

    [Fact]
    public async Task The_exit_code_and_errors_are_reported()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stand-in program is a shell script.");
        var bin = _files.CreateDirectory("bin");
        var program = TestProgram.Create(bin, "failing-tool");
        File.WriteAllText(program, "#!/bin/sh\necho \"refused: $1\" >&2\nexit 3\n");
        var runner = new ToolRunner(new ExecutableLocator(EditorTestFiles.PathEnvironment(bin)));

        var result = await runner.RunAsync("failing-tool", ["first argument"], input: null, Ct);

        result.ExitCode.ShouldBe(3);
        result.Error.ShouldBe("refused: first argument\n");
    }

    [Fact]
    public async Task A_program_that_is_not_installed_is_reported()
    {
        var runner = new ToolRunner(new ExecutableLocator(EditorTestFiles.PathEnvironment(_files.CreateDirectory("empty"))));

        runner.IsAvailable("sort").ShouldBeFalse();
        await Should.ThrowAsync<ToolUnavailableException>(() => runner.RunAsync("sort", [], input: null, Ct));
    }
}
