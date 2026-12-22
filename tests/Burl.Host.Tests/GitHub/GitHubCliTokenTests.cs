using Burl.Host.GitHub;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Burl.Host.Tests.GitHub;

public sealed class GitHubCliTokenTests
{
    private readonly IToolRunner _tools = Substitute.For<IToolRunner>();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private GitHubCliToken Cli => new(_tools, NullLogger<GitHubCliToken>.Instance);

    [Fact]
    public async Task The_token_of_github_com_is_read()
    {
        _tools.RunAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(new ToolResult(0, "gho_cli\n", string.Empty));

        (await Cli.ReadAsync(Ct)).ShouldBe("gho_cli");

        await _tools.Received(1).RunAsync(
            "gh", Arg.Is<IReadOnlyList<string>>(arguments => arguments.SequenceEqual(new[] { "auth", "token", "--hostname", "github.com" })), null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_cli_that_is_not_signed_in_has_no_token()
    {
        _tools.RunAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(new ToolResult(1, string.Empty, "no oauth token found for github.com"));

        (await Cli.ReadAsync(Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task A_missing_cli_has_no_token()
    {
        _tools.RunAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).ThrowsAsync(new ToolUnavailableException("'gh' is not installed."));

        (await Cli.ReadAsync(Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task A_cli_that_hangs_has_no_token()
    {
        _tools.RunAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).ThrowsAsync(new TimeoutException());

        (await Cli.ReadAsync(Ct)).ShouldBeNull();
    }
}
