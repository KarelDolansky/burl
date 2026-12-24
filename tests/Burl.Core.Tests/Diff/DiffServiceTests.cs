using System.Globalization;
using System.Text.RegularExpressions;
using Burl.Core.Content;
using Burl.Core.Diff;
using Burl.Core.Repositories;
using Burl.Core.Tests.Infrastructure;
using Burl.Testing;

namespace Burl.Core.Tests.Diff;

public sealed partial class DiffServiceTests : IAsyncDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();
    private RepositoryContext? _context;

    public DiffServiceTests()
    {
        _repository.WriteFile("file.txt", Lines("one", "two", "three", "four", "five", "six", "seven", "eight"));
        _repository.Commit("First");
        _repository.WriteFile("file.txt", Lines("one", "TWO", "three", "five", "six  ", "seven", "", "eight", "nine"));
        _repository.Commit("Second");
        _repository.WriteFile("file.txt", Lines("zero", "one", "TWO", "three", "five", "six", "seven", "eight", "nine"));
        _repository.Git("add", "file.txt");
        _repository.WriteFile("file.txt", Lines("zero", "one", "TWO", "three", "five", "six\t", "seven", "", "", "eight", "nine", "ten"));
    }

    public async ValueTask DisposeAsync()
    {
        if (_context is not null)
        {
            await _context.DisposeAsync();
        }

        _repository.Dispose();
    }

    public static TheoryData<string, string, WhitespaceMode> Comparisons()
    {
        var data = new TheoryData<string, string, WhitespaceMode>();
        (string From, string To)[] pairs =
        [
            ("index", "worktree"),
            ("HEAD", "index"),
            ("HEAD", "worktree"),
            ("HEAD~1", "HEAD"),
            ("HEAD~1", "worktree"),
            ("worktree", "index"),
            ("index", "HEAD~1"),
            ("worktree", "HEAD~1"),
            ("HEAD", "HEAD~1"),
        ];
        foreach (var (from, to) in pairs)
        {
            foreach (var mode in Enum.GetValues<WhitespaceMode>())
            {
                data.Add(from, to, mode);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Comparisons))]
    public async Task GetHunksAsync_MatchesGitDiffRunDirectly(string from, string to, WhitespaceMode whitespace)
    {
        var hunks = await GetHunksAsync(FileSide.Parse(from), FileSide.Parse(to), "file.txt", null, whitespace);

        hunks.IsBinary.ShouldBeFalse();
        hunks.Hunks.ShouldBe(GitDirect([.. DiffService.SideArguments(FileSide.Parse(from), FileSide.Parse(to)), "--", "file.txt"], whitespace));
    }

    [Fact]
    public async Task GetHunksAsync_ExpectedRangesForAKnownChange()
    {
        var hunks = await GetHunksAsync(FileSide.Parse("HEAD~1"), FileSide.Parse("HEAD"), "file.txt", null, WhitespaceMode.None);

        hunks.Hunks.ShouldBe(
        [
            new Hunk(2, 1, 2, 1),
            new Hunk(4, 1, 3, 0),
            new Hunk(6, 1, 5, 1),
            new Hunk(7, 0, 7, 1),
            new Hunk(8, 0, 9, 1),
        ]);
    }

    [Fact]
    public async Task GetHunksAsync_ComparesAConflictWithTheCommonAncestor()
    {
        using var repository = TestRepository.Create();
        repository.WriteFile("a.txt", "one\ntwo\nthree\n");
        repository.Commit("Initial");
        repository.Git("switch", "--quiet", "--create", "topic");
        repository.DeleteFile("a.txt");
        repository.Commit("Topic");
        repository.Git("switch", "--quiet", "main");
        repository.WriteFile("a.txt", "one\nchanged\nthree\n");
        repository.Commit("Main");
        repository.TryGit("merge", "topic").ExitCode.ShouldBe(1);
        await using var context = await Infrastructure.Repositories.OpenAsync(repository.Path);
        Task<FileHunks> CompareAsync() =>
            DiffService.GetHunksAsync(context, FileSide.ConflictBase, FileSide.WorkingTree, "a.txt", null, WhitespaceMode.None, TestContext.Current.CancellationToken);

        (await CompareAsync()).Hunks.ShouldBe([new Hunk(2, 1, 2, 1)]);

        repository.DeleteFile("a.txt");

        (await CompareAsync()).Hunks.ShouldBe([new Hunk(1, 3, 0, 0)]);
    }

    [Fact]
    public async Task GetHunksAsync_FollowsARename()
    {
        _repository.Git("reset", "--quiet", "--hard");
        _repository.Git("mv", "file.txt", "renamed file.txt");
        _repository.WriteFile("renamed file.txt", Lines("one", "TWO", "three", "five", "six  ", "seven", "", "eight", "nine", "added"));
        _repository.Git("add", "--all");

        var hunks = await GetHunksAsync(FileSide.Parse("HEAD"), FileSide.Index, "renamed file.txt", "file.txt", WhitespaceMode.None);

        hunks.Hunks.ShouldBe([new Hunk(9, 0, 10, 1)]);
        hunks.Hunks.ShouldBe(GitDirect(["-M", "--cached", "HEAD", "--", "file.txt", "renamed file.txt"], WhitespaceMode.None, renames: true));
    }

    [Fact]
    public async Task GetHunksAsync_BinaryFilesHaveNoHunks()
    {
        _repository.WriteFile("data.bin", new byte[] { 0, 1, 2 });
        _repository.Commit("Binary");
        _repository.WriteFile("data.bin", new byte[] { 0, 1, 3 });

        var hunks = await GetHunksAsync(FileSide.Index, FileSide.WorkingTree, "data.bin", null, WhitespaceMode.None);

        hunks.IsBinary.ShouldBeTrue();
        hunks.Hunks.ShouldBeEmpty();
    }

    [Fact]
    public async Task GetHunksAsync_NonUtf8ContentDoesNotMatter()
    {
        _repository.WriteFile("legacy.txt", [0x50, 0xF8, 0xED, 0x6C, 0x69, 0x9A, (byte)'\n', (byte)'a', (byte)'\n']);
        _repository.Commit("Legacy");
        _repository.WriteFile("legacy.txt", [0x50, 0xF8, 0xED, 0x6C, 0x69, 0x9E, (byte)'\n', (byte)'a', (byte)'\n']);

        var hunks = await GetHunksAsync(FileSide.Index, FileSide.WorkingTree, "legacy.txt", null, WhitespaceMode.None);

        hunks.Hunks.ShouldBe([new Hunk(1, 1, 1, 1)]);
    }

    [Fact]
    public async Task GetAlgorithmAsync_UsesTheUsersSettingOrHistogram()
    {
        _context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var token = TestContext.Current.CancellationToken;

        (await DiffService.GetAlgorithmAsync(_context, token)).ShouldBe("histogram");
        _repository.Git("config", "diff.algorithm", "patience");
        (await DiffService.GetAlgorithmAsync(_context, token)).ShouldBe("patience");
        _repository.Git("config", "diff.algorithm", "default");
        (await DiffService.GetAlgorithmAsync(_context, token)).ShouldBe("myers");
    }

    [Theory]
    [InlineData("histogram", 1)]
    [InlineData("patience", 2)]
    public async Task GetHunksAsync_FollowsAnAlgorithmChangedAfterTheOpening(string configured, int comparisons)
    {
        _repository.WriteFile("a.txt", "one\n").Commit("Initial");
        _repository.WriteFile("a.txt", "two\n");
        _context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        using var runner = new ObservedGitRunner(_context.Runner);
        _repository.Git("config", "diff.algorithm", configured);

        var hunks = await DiffService.GetHunksAsync(
            _context with { Runner = runner }, FileSide.Index, FileSide.WorkingTree, "a.txt", null, WhitespaceMode.None, TestContext.Current.CancellationToken);

        hunks.Hunks.ShouldBe([new Hunk(1, 1, 1, 1)]);
        var diffs = runner.Requests.Where(request => request.Subcommand == "diff").ToList();
        diffs.Count.ShouldBe(comparisons);
        diffs[^1].Arguments.ShouldContain("--diff-algorithm=" + configured);
    }

    [Theory]
    [InlineData("worktree", "worktree")]
    [InlineData("index", "index")]
    public async Task GetHunksAsync_RejectsComparingASideWithItself(string from, string to) =>
        await Should.ThrowAsync<ArgumentException>(() => GetHunksAsync(FileSide.Parse(from), FileSide.Parse(to), "file.txt", null, WhitespaceMode.None));

    [Fact]
    public async Task GetHunksAsync_RejectsPathsOutsideTheRepository() =>
        await Should.ThrowAsync<InvalidRepositoryPathException>(() => GetHunksAsync(FileSide.Index, FileSide.WorkingTree, "../x", null, WhitespaceMode.None));

    private async Task<FileHunks> GetHunksAsync(FileSide from, FileSide to, string path, string? oldPath, WhitespaceMode whitespace)
    {
        _context ??= await Infrastructure.Repositories.OpenAsync(_repository.Path);
        return await DiffService.GetHunksAsync(_context, from, to, path, oldPath, whitespace, TestContext.Current.CancellationToken);
    }

    /// <summary>Hunk ranges straight from plain git, read with a separate pattern.</summary>
    private List<Hunk> GitDirect(IReadOnlyList<string> sidesAndPaths, WhitespaceMode whitespace, bool renames = false)
    {
        List<string> arguments = ["diff", "-U0", "--diff-algorithm=histogram", .. DiffService.WhitespaceArguments(whitespace)];
        if (!renames)
        {
            arguments.Add("--no-renames");
        }

        arguments.AddRange(sidesAndPaths);
        return [.. _repository.Git(arguments).Split('\n')
            .Select(line => HeaderPattern().Match(line))
            .Where(match => match.Success)
            .Select(match => new Hunk(
                int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture),
                match.Groups[2].Success ? int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) : 1,
                int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture),
                match.Groups[4].Success ? int.Parse(match.Groups[4].Value, CultureInfo.InvariantCulture) : 1))];
    }

    private static string Lines(params string[] lines) => string.Join('\n', lines) + "\n";

    [GeneratedRegex(@"^@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@")]
    private static partial Regex HeaderPattern();
}
