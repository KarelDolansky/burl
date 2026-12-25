using Burl.Core.Branches;
using Burl.Core.Git;
using Burl.Core.Tests.Infrastructure;
using Burl.Testing;

namespace Burl.Core.Tests.Git;

/// <summary>A write that is stopped leaves half of the files changed, so its time limit counts only while nothing works.</summary>
public sealed class WriteTimeLimitTests : IDisposable
{
    private static readonly GitOptions Options = new() { HookTimeout = TimeSpan.FromSeconds(2) };
    private readonly TestRepository _repository = TestRepository.Create();

    public void Dispose() => _repository.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("for step in 1 2 3 4 5 6 7 8 9; do sleep 0.5; done")]
    [InlineData("while :; do :; done & busy=$!; sleep 4.5; kill $busy")]
    public async Task WriteIsNotStoppedWhileAFilterWorks(string work)
    {
        var filter = new SlowFilter(_repository, work);

        await SwitchAsync();

        File.ReadAllText(filter.File).ShouldBe("content\n");
        _repository.Git("symbolic-ref", "--short", "HEAD").ShouldBe("topic");
        _repository.Git("status", "--porcelain").ShouldBeEmpty();
    }

    [Fact]
    public async Task WriteThatDoesNothing_IsStoppedAndSaysWhatToDoWithTheFiles()
    {
        _ = new SlowFilter(_repository, "sleep 30");

        var exception = await Should.ThrowAsync<GitTimeoutException>(SwitchAsync);

        exception.Message.ShouldBe(
            "git switch --quiet --no-guess topic did nothing for 2 s and was stopped. Some files may have their new content already and look like changes of yours: discard the changes you did not make, then try again.");
    }

    private async Task SwitchAsync()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        await BranchService.SwitchAsync(Writers.CreateTrusting(Options), context, "topic", Token);
    }
}
