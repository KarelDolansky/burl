using Burl.Host.Frontend;

namespace Burl.Host.Tests.Frontend;

public sealed class FrontendOptionsValidatorTests
{
    private readonly FrontendOptionsValidator _validator = new();

    [Fact]
    public void No_dev_server_is_valid()
    {
        _validator.Validate(null, new FrontendOptions()).Succeeded.ShouldBeTrue();
    }

    [Theory]
    [InlineData("http://127.0.0.1:5173")]
    [InlineData("http://localhost:5173")]
    public void Loopback_http_dev_server_is_valid(string url)
    {
        _validator.Validate(null, new FrontendOptions { DevServerUrl = new Uri(url) }).Succeeded.ShouldBeTrue();
    }

    [Theory]
    [InlineData("https://127.0.0.1:5173")]
    [InlineData("http://192.0.2.10:5173")]
    [InlineData("http://dev.example.com:5173")]
    public void Non_loopback_or_non_http_dev_server_is_invalid(string url)
    {
        var result = _validator.Validate(null, new FrontendOptions { DevServerUrl = new Uri(url) });

        result.Failed.ShouldBeTrue();
        result.FailureMessage.ShouldContain("DevServerUrl");
    }
}
