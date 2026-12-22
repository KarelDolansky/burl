using Burl.Core.Blame;
using Burl.Core.History;
using Burl.Core.Refs;
using Burl.Core.Repositories;
using Burl.Testing;

namespace Burl.Core.Tests.Parsing;

/// <summary>Commits whose dates only other programs write; git stores them as they are.</summary>
public sealed class CommitDateTests : IDisposable
{
    private static readonly DateTimeOffset Latest = new(9999, 12, 31, 9, 59, 59, TimeSpan.Zero);

    /// <summary>git blame on Windows holds the seconds in 32 bits; everything else prints the date as it is stored.</summary>
    private static readonly DateTimeOffset? LatestBlamedOnWindows =
        OperatingSystem.IsWindows() ? DateTimeOffset.FromUnixTimeSeconds(uint.MaxValue) : null;

    private readonly TestRepository _repository = TestRepository.Create();

    public static TheoryData<string, DateTimeOffset, TimeSpan, DateTimeOffset?> Dates => new()
    {
        { "1700000000 +0530", DateTimeOffset.FromUnixTimeSeconds(1700000000), new TimeSpan(5, 30, 0), null },
        { "1700000000 -0330", DateTimeOffset.FromUnixTimeSeconds(1700000000), new TimeSpan(-3, -30, 0), null },
        { "1700000000 +051800", DateTimeOffset.FromUnixTimeSeconds(1700000000), TimeSpan.Zero, null },
        { "1700000000 +9999", DateTimeOffset.FromUnixTimeSeconds(1700000000), TimeSpan.Zero, null },
        { "99999999999999 +0000", Latest, TimeSpan.Zero, LatestBlamedOnWindows },
        { "99999999999999999999999 +0000", DateTimeOffset.UnixEpoch, TimeSpan.Zero, LatestBlamedOnWindows },
        { "yesterday", DateTimeOffset.UnixEpoch, TimeSpan.Zero, null },
    };

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _repository.Dispose();

    [Theory]
    [MemberData(nameof(Dates))]
    public async Task EveryViewShowsACommitWithAnyDate(string date, DateTimeOffset expected, TimeSpan offset, DateTimeOffset? blamed)
    {
        _repository.WriteFile("a.txt", "one\n").Commit("Initial");
        var commit = CommitDated(date);
        _repository.Git("update-ref", "refs/heads/odd", commit);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var log = await HistoryService.GetLogAsync(context, new LogQuery { Revisions = ["odd"] }, new HistoryOptions(), new HistoryCache(), Token);
        ShouldBeAt(log.Commits.ShouldHaveSingleItem().AuthorDate, expected, offset);

        var detail = await CommitService.GetAsync(context, "odd", Token);
        ShouldBeAt(detail.Author.Date, expected, offset);
        ShouldBeAt(detail.Committer.Date, expected, offset);

        var refs = await RefService.ListAsync(context, Token);
        ShouldBeAt(refs.Single(r => r.Name == "odd").Tip.CommittedAt, expected, offset);

        var chunks = new List<BlameChunk>();
        await foreach (var chunk in BlameService.StreamAsync(context, commit, "a.txt", Token))
        {
            chunks.Add(chunk);
        }

        ShouldBeAt(chunks.ShouldHaveSingleItem().Commit.ShouldNotBeNull().AuthorDate, blamed ?? expected, offset);
    }

    private static void ShouldBeAt(DateTimeOffset actual, DateTimeOffset expected, TimeSpan offset)
    {
        actual.ShouldBe(expected);
        actual.Offset.ShouldBe(offset);
    }

    private string CommitDated(string date)
    {
        var file = Path.Combine(_repository.GitDirectory, "commit-object");
        var identity = $"{GitCli.AuthorName} <{GitCli.AuthorEmail}> {date}";
        File.WriteAllText(file, $"tree {_repository.Git("rev-parse", "HEAD^{tree}")}\nauthor {identity}\ncommitter {identity}\n\nOdd date\n");
        return _repository.Git("hash-object", "-t", "commit", "-w", "--literally", file);
    }
}
