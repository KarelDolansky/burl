using Burl.Host.GitHub;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Burl.Host.Tests.GitHub;

public sealed class SecretToolTokenStoreTests
{
    private static readonly string[] Attributes = ["service", "burl", "account", "github.com"];

    private readonly IToolRunner _tools = Substitute.For<IToolRunner>();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_secret_goes_through_standard_input_only()
    {
        Answer(new ToolResult(0, string.Empty, string.Empty));

        await new SecretToolTokenStore(_tools).WriteAsync("secret-value", Ct);

        await _tools.Received(1).RunAsync(
            "secret-tool",
            Arg.Is<IReadOnlyList<string>>(arguments => arguments.SequenceEqual(new[] { "store", "--label=Burl: GitHub sign-in" }.Concat(Attributes))),
            "secret-value",
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task The_stored_secret_is_read_back()
    {
        Answer(new ToolResult(0, "secret-value", string.Empty));

        (await new SecretToolTokenStore(_tools).ReadAsync(Ct)).ShouldBe("secret-value");

        await _tools.Received(1).RunAsync(
            "secret-tool", Arg.Is<IReadOnlyList<string>>(arguments => arguments.SequenceEqual(new[] { "lookup" }.Concat(Attributes))), null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_missing_secret_reads_as_none()
    {
        Answer(new ToolResult(1, string.Empty, string.Empty));

        (await new SecretToolTokenStore(_tools).ReadAsync(Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task A_keyring_that_cannot_be_reached_is_reported()
    {
        Answer(new ToolResult(1, string.Empty, "Cannot autolaunch D-Bus without X11 $DISPLAY"));
        var store = new SecretToolTokenStore(_tools);

        var failure = await Should.ThrowAsync<TokenStoreUnavailableException>(() => store.ReadAsync(Ct));
        failure.Message.ShouldContain("D-Bus");
        await Should.ThrowAsync<TokenStoreUnavailableException>(() => store.WriteAsync("secret-value", Ct));
        await Should.ThrowAsync<TokenStoreUnavailableException>(() => store.DeleteAsync(Ct));
    }

    [Fact]
    public async Task A_missing_secret_tool_is_reported()
    {
        _tools.RunAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).ThrowsAsync(new ToolUnavailableException("'secret-tool' is not installed."));

        await Should.ThrowAsync<TokenStoreUnavailableException>(() => new SecretToolTokenStore(_tools).ReadAsync(Ct));
    }

    [Fact]
    public async Task Deleting_clears_the_secret()
    {
        Answer(new ToolResult(0, string.Empty, string.Empty));

        await new SecretToolTokenStore(_tools).DeleteAsync(Ct);

        await _tools.Received(1).RunAsync(
            "secret-tool", Arg.Is<IReadOnlyList<string>>(arguments => arguments.SequenceEqual(new[] { "clear" }.Concat(Attributes))), null, Arg.Any<CancellationToken>());
    }

    private void Answer(ToolResult result) =>
        _tools.RunAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(result);
}
