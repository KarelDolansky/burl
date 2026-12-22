using Burl.Host.GitHub;

namespace Burl.Host.Tests.GitHub;

public sealed class GitHubOptionsValidatorTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("Iv23liExample01")]
    [InlineData("Iv1.0123456789abcdef")]
    public void Valid_client_ids_pass(string? clientId) =>
        new GitHubOptionsValidator().Validate(null, new GitHubOptions { ClientId = clientId }).Succeeded.ShouldBeTrue();

    [Theory]
    [InlineData("")]
    [InlineData("client id")]
    [InlineData("a&b=c")]
    public void Other_client_ids_fail(string clientId) =>
        new GitHubOptionsValidator().Validate(null, new GitHubOptions { ClientId = clientId }).Failed.ShouldBeTrue();

    [Fact]
    public void A_too_short_request_timeout_fails() =>
        new GitHubOptionsValidator().Validate(null, new GitHubOptions { RequestTimeout = TimeSpan.FromMilliseconds(10) }).Failed.ShouldBeTrue();
}
