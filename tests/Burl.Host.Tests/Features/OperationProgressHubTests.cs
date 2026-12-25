using Burl.Core.Remotes;
using Burl.Host.Features.Remotes;
using Microsoft.Extensions.Time.Testing;

namespace Burl.Host.Tests.Features;

public sealed class OperationProgressHubTests
{
    private const string Repository = "r1";
    private const string Operation = "fetch-1";

    private readonly FakeTimeProvider _time = new();
    private readonly OperationProgressHub _hub;

    public OperationProgressHubTests() => _hub = new OperationProgressHub(_time);

    [Fact]
    public void A_subscriber_waits_for_an_operation_that_has_yet_to_start()
    {
        using var subscription = _hub.Subscribe(Repository, Operation);

        subscription.Progress.Completion.IsCompleted.ShouldBeFalse();
        _hub.Publish(Repository, Operation).Dispose();
        subscription.Progress.Completion.IsCompleted.ShouldBeTrue();
    }

    [Fact]
    public void A_subscriber_of_an_ended_operation_does_not_wait()
    {
        _hub.Publish(Repository, Operation).Dispose();

        using var late = _hub.Subscribe(Repository, Operation);
        using var other = _hub.Subscribe(Repository, "fetch-2");

        late.Progress.Completion.IsCompleted.ShouldBeTrue();
        other.Progress.Completion.IsCompleted.ShouldBeFalse();
    }

    [Fact]
    public void Ended_operations_are_forgotten_after_a_while()
    {
        _hub.Publish(Repository, Operation).Dispose();
        _time.Advance(OperationProgressHub.EndedLifetime + TimeSpan.FromSeconds(1));
        _hub.Publish(Repository, "fetch-2").Dispose();

        using var subscription = _hub.Subscribe(Repository, Operation);

        subscription.Progress.Completion.IsCompleted.ShouldBeFalse();
    }

    [Fact]
    public async Task Progress_says_when_a_pull_cannot_be_cancelled_any_more()
    {
        using var subscription = _hub.Subscribe("repo", "pull-1");
        using var publisher = _hub.Publish("repo", "pull-1");

        publisher.Report("Receiving objects:  45% (9/20)");
        (await subscription.Progress.ReadAsync(TestContext.Current.CancellationToken)).ShouldBe(new RemoteProgress("Receiving objects:  45% (9/20)", 45, CanCancel: true));
        publisher.StartWriting();
        (await subscription.Progress.ReadAsync(TestContext.Current.CancellationToken)).ShouldBe(new RemoteProgress("Updating files", null, CanCancel: false));
        publisher.Report("Updating files:  50% (1/2)");
        (await subscription.Progress.ReadAsync(TestContext.Current.CancellationToken)).ShouldBe(new RemoteProgress("Updating files:  50% (1/2)", 50, CanCancel: false));
    }
}
