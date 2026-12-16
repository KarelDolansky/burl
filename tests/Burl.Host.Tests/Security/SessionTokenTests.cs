using Burl.Host.Security;

namespace Burl.Host.Tests.Security;

public sealed class SessionTokenTests
{
    [Fact]
    public void Token_is_url_safe_and_has_256_bits()
    {
        var token = new SessionToken();

        token.Value.Length.ShouldBe(43);
        token.Value.ShouldAllBe(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_');
    }

    [Fact]
    public void Each_instance_has_a_different_token()
    {
        new SessionToken().Value.ShouldNotBe(new SessionToken().Value);
    }

    [Fact]
    public void Matches_only_the_exact_token()
    {
        var token = new SessionToken();

        token.Matches(token.Value).ShouldBeTrue();
        token.Matches(null).ShouldBeFalse();
        token.Matches(string.Empty).ShouldBeFalse();
        token.Matches(token.Value[..^1]).ShouldBeFalse();
        token.Matches(token.Value + "x").ShouldBeFalse();
        token.Matches(token.Value.ToUpperInvariant()).ShouldBeFalse();
    }
}
