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

    [Theory]
    [InlineData("a\nb\n", "a\r\nb\r\n", LineEndingStyle.Lf, LineEndingStyle.CrLf, true)]
    [InlineData("a\r\nb\r\n", "a\nb\n", LineEndingStyle.CrLf, LineEndingStyle.Lf, true)]
    [InlineData("a\nb\nc\n", "a\nb\r\nc\n", LineEndingStyle.Lf, LineEndingStyle.CrLf, true)]
    [InlineData("a\r\nb\nc", "a\nb\nc", LineEndingStyle.CrLf, LineEndingStyle.Lf, true)]
    [InlineData("a\r\nb\nc\r\n", "A\nB\nC\n", LineEndingStyle.Mixed, LineEndingStyle.Lf, false)]
    [InlineData("a\nb\n", "new\r\na\r\nb\r\n", LineEndingStyle.Lf, LineEndingStyle.CrLf, false)]
    [InlineData("a\nb", "a\r\nb", LineEndingStyle.Lf, LineEndingStyle.CrLf, true)]
    public async Task GetHunksAsync_TellsChangedLineEndings(string old, string current, LineEndingStyle from, LineEndingStyle to, bool only)
    {
        _repository.Git("config", "core.autocrlf", "false");
        _repository.WriteFile("endings.txt", old);
        _repository.Commit("Endings");
        _repository.WriteFile("endings.txt", current);

        var hunks = await GetHunksAsync(FileSide.Index, FileSide.WorkingTree, "endings.txt", null, WhitespaceMode.None);

        hunks.Hunks.ShouldNotBeEmpty();
        hunks.LineEndings.ShouldBe(new LineEndingChange(from, to, only));
    }

    [Theory]
    [InlineData("a\r\nb\r\n", "a\r\nB\r\n")]
    [InlineData("a\nb\n", "a\nb\nc\r\n")]
    [InlineData("a\nb", "a\nb\n")]
    [InlineData("a\nb\r\n", "a\n")]
    public async Task GetHunksAsync_OtherChangesDoNotChangeLineEndings(string old, string current)
    {
        _repository.Git("config", "core.autocrlf", "false");
        _repository.WriteFile("endings.txt", old);
        _repository.Commit("Endings");
        _repository.WriteFile("endings.txt", current);

        var hunks = await GetHunksAsync(FileSide.Index, FileSide.WorkingTree, "endings.txt", null, WhitespaceMode.None);

        hunks.Hunks.ShouldNotBeEmpty();
        hunks.LineEndings.ShouldBeNull();
    }

    [Fact]
    public async Task GetHunksAsync_LineEndingsThatGitConvertsDidNotChange()
    {
        _repository.Git("config", "core.autocrlf", "false");
        _repository.WriteFile(".gitattributes", "*.txt text\n");
        _repository.WriteFile("endings.txt", "a\nb\n");
        _repository.Commit("Endings");
        _repository.WriteFile("endings.txt", "a\r\nB\r\n");

        var hunks = await GetHunksAsync(FileSide.Index, FileSide.WorkingTree, "endings.txt", null, WhitespaceMode.None);

        hunks.Hunks.ShouldBe([new Hunk(2, 1, 2, 1)]);
        hunks.LineEndings.ShouldBeNull();
    }

    [Fact]
    public async Task GetHunksAsync_TellsAChangedMode()
    {
        _repository.Git("reset", "--quiet", "--hard");
        _repository.Git("update-index", "--chmod=+x", "file.txt");

        var executable = await GetHunksAsync(FileSide.Parse("HEAD"), FileSide.Index, "file.txt", null, WhitespaceMode.None);
        var parent = await GetHunksAsync(FileSide.Parse("HEAD~1"), FileSide.Parse("HEAD"), "file.txt", null, WhitespaceMode.None);

        executable.Hunks.ShouldBeEmpty();
        executable.Mode.ShouldBe(new ModeChange("100644", "100755"));
        parent.Hunks.ShouldNotBeEmpty();
        parent.Mode.ShouldBeNull();
    }

    [Fact]
    public async Task GetHunksAsync_TellsAFileThatBecameALink()
    {
        _repository.Git("reset", "--quiet", "--hard");
        var blob = _repository.Git("rev-parse", "HEAD:file.txt").Trim();
        _repository.Git("update-index", "--cacheinfo", $"120000,{blob},file.txt");

        var hunks = await GetHunksAsync(FileSide.Parse("HEAD"), FileSide.Index, "file.txt", null, WhitespaceMode.None);

        hunks.Hunks.Count.ShouldBe(2);
        hunks.Mode.ShouldBe(new ModeChange("100644", "120000"));
    }

    [Fact]
    public async Task GetHunksAsync_AnAddedFileHasNoChangedMode()
    {
        _repository.WriteFile("added.txt", "old mode 100644\nnew mode 100755\n");
        _repository.Git("add", "added.txt");

        var hunks = await GetHunksAsync(FileSide.Parse("HEAD"), FileSide.Index, "added.txt", null, WhitespaceMode.None);

        hunks.Hunks.ShouldBe([new Hunk(0, 0, 1, 2)]);
        hunks.Mode.ShouldBeNull();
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

    [Fact]
    public async Task GetHunksAsync_DoesNotWaitForHistogramWithManyChangesInALongFile()
    {
        const int Lines = 50_000;
        _repository.WriteFile("data.txt", string.Concat(Enumerable.Range(0, Lines).Select(line => $"row {line}\n"))).Commit("Initial");
        _repository.WriteFile("data.txt", string.Concat(Enumerable.Range(0, Lines).Select(line => line % 2 == 0 ? $"row {line}\n" : $"changed {line}\n")));
        _context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        using var runner = new ObservedGitRunner(_context.Runner);

        var hunks = await DiffService.GetHunksAsync(
            _context with { Runner = runner }, FileSide.Index, FileSide.WorkingTree, "data.txt", null, WhitespaceMode.None, TestContext.Current.CancellationToken);

        hunks.Hunks.ShouldBe(Enumerable.Range(1, Lines / 2).Select(change => new Hunk(2 * change, 1, 2 * change, 1)));
        runner.Requests.Last(request => request.Subcommand == "diff").Arguments.ShouldContain("--diff-algorithm=patience");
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
