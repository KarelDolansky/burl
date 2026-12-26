using Burl.Core.Git;
using NSubstitute;

namespace Burl.Core.Tests.Git;

public sealed class BoundedGitRunnerTests
{
    [Fact]
    public async Task EveryKindOfInvocationEndsTheSearch()
    {
        var inner = Substitute.For<IGitRunner>();
        var runner = new BoundedGitRunner(inner, "/above");
        var request = new GitRequest(".", "status");
        var token = TestContext.Current.CancellationToken;

        await runner.RunAsync(request, token);
        await runner.RunStreamingAsync(request, (_, _) => Task.CompletedTask, token);
        await runner.RunInteractiveAsync(request, (_, _, _) => Task.CompletedTask, token);

        await inner.Received(1).RunAsync(Arg.Is<GitRequest>(r => r.SearchEnd == "/above"), token);
        await inner.Received(1).RunStreamingAsync(Arg.Is<GitRequest>(r => r.SearchEnd == "/above"), Arg.Any<Func<Stream, CancellationToken, Task>>(), token);
        await inner.Received(1).RunInteractiveAsync(Arg.Is<GitRequest>(r => r.SearchEnd == "/above"), Arg.Any<Func<Stream, Stream, CancellationToken, Task>>(), token);
    }
}
