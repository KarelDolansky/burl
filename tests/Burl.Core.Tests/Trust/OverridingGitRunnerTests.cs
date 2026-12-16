using Burl.Core.Git;
using Burl.Core.Trust;
using NSubstitute;

namespace Burl.Core.Tests.Trust;

public sealed class OverridingGitRunnerTests
{
    private static readonly KeyValuePair<string, string> Fixed = new("core.fsmonitor", "false");
    private static readonly KeyValuePair<string, string> Own = new("burl.own", "1");

    [Fact]
    public async Task EveryKindOfInvocationGetsTheOverridesFirst()
    {
        var inner = Substitute.For<IGitRunner>();
        var runner = new OverridingGitRunner(inner, [Fixed]);
        var request = new GitRequest(".", "status") { ConfigOverrides = [Own] };
        var token = TestContext.Current.CancellationToken;

        await runner.RunAsync(request, token);
        await runner.RunStreamingAsync(request, (_, _) => Task.CompletedTask, token);
        await runner.RunInteractiveAsync(request, (_, _, _) => Task.CompletedTask, token);

        await inner.Received(1).RunAsync(Arg.Is<GitRequest>(r => r.ConfigOverrides.SequenceEqual(new[] { Fixed, Own })), token);
        await inner.Received(1).RunStreamingAsync(Arg.Is<GitRequest>(r => r.ConfigOverrides.SequenceEqual(new[] { Fixed, Own })), Arg.Any<Func<Stream, CancellationToken, Task>>(), token);
        await inner.Received(1).RunInteractiveAsync(Arg.Is<GitRequest>(r => r.ConfigOverrides.SequenceEqual(new[] { Fixed, Own })), Arg.Any<Func<Stream, Stream, CancellationToken, Task>>(), token);
    }
}
