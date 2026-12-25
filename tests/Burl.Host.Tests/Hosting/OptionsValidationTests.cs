using Burl.Host.Tests.Infrastructure;
using Microsoft.Extensions.Options;

namespace Burl.Host.Tests.Hosting;

public sealed class OptionsValidationTests
{
    [Theory]
    [InlineData("Burl:Git:DefaultTimeout", "00:00:00", "DefaultTimeout")]
    [InlineData("Burl:Content:MaxInlineBytes", "0", "MaxInlineBytes")]
    [InlineData("Burl:Content:FallbackEncoding", "no-such-encoding", "FallbackEncoding")]
    [InlineData("Burl:History:SlowFirstPage", "00:10:01", "SlowFirstPage")]
    [InlineData("Burl:Ssh:ReadyConnections", "9", "ReadyConnections")]
    [InlineData("Burl:Watcher:Debounce", "00:00:00.009", "Debounce")]
    [InlineData("Burl:DiscardBackups:MaxBytes", "0", "MaxBytes")]
    [InlineData("Burl:BackgroundFetch:Interval", "00:00:59", "Interval")]
    public async Task A_value_that_does_not_fit_stops_the_start(string key, string value, string named)
    {
        var failure = await Should.ThrowAsync<OptionsValidationException>(() => TestBurlHost.StartAsync(new Dictionary<string, string?> { [key] = value }));

        failure.Message.ShouldContain(named);
    }
}
