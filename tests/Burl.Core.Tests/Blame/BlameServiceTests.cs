using Burl.Core.Blame;
using Burl.Core.Repositories;
using Burl.Testing;

namespace Burl.Core.Tests.Blame;

public sealed class BlameServiceTests : IDisposable
{
    private static readonly Dictionary<string, string> Bob = new()
    {
        ["GIT_AUTHOR_NAME"] = "Bob Example",
        ["GIT_AUTHOR_EMAIL"] = "bob@example.com",
        ["GIT_AUTHOR_DATE"] = "2024-03-01T14:30:00+05:30",
        ["GIT_COMMITTER_DATE"] = "2024-03-02T08:00:00-02:00",
    };

    private readonly TestRepository _repository = TestRepository.Create();

    public void Dispose() => _repository.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task NamesTheCommitOfEveryLineAndItsPreviousRevision()
    {
        _repository.WriteFile("a.txt", "one\ntwo\nthree\nfour\n");
        var first = _repository.Commit("Add four lines");
        _repository.WriteFile("a.txt", "one\nTWO\nthree\nFOUR\nfive\n");
        var second = CommitAs(Bob, "Change two lines");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var chunks = await BlameAsync(context, "HEAD", "a.txt");

        LineOwners(chunks, 5).ShouldBe([first, second, first, second, second]);
        chunks.Count(chunk => chunk.Commit is not null).ShouldBe(2);
        var bob = chunks.Select(chunk => chunk.Commit).Single(commit => commit?.Id == second)!;
        bob.AuthorName.ShouldBe("Bob Example");
        bob.AuthorEmail.ShouldBe("bob@example.com");
        bob.AuthorDate.ShouldBe(DateTimeOffset.Parse("2024-03-01T14:30:00+05:30", System.Globalization.CultureInfo.InvariantCulture));
        bob.AuthorDate.Offset.ShouldBe(TimeSpan.FromMinutes(330));
        bob.CommitterDate.Offset.ShouldBe(TimeSpan.FromHours(-2));
        bob.Summary.ShouldBe("Change two lines");
        bob.IsBoundary.ShouldBeFalse();
        bob.PreviousCommit.ShouldBe(first);
        bob.PreviousPath.ShouldBe("a.txt");
        var alice = chunks.Select(chunk => chunk.Commit).Single(commit => commit?.Id == first)!;
        alice.IsBoundary.ShouldBeTrue();
        alice.PreviousCommit.ShouldBeNull();
        chunks.Where(chunk => chunk.CommitId == first).ShouldAllBe(chunk => chunk.SourcePath == "a.txt");
    }

    [Fact]
    public async Task LooksThroughTheCommitsOfAList()
    {
        var (first, format) = CommitAndFormat();
        _repository.WriteFile("list", $"# Formatting\n{format}\n").Git("config", "blame.ignoreRevsFile", _repository.FullPath("list"));
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        LineOwners(await BlameAsync(context, "HEAD", "a.txt"), 3).ShouldBe([first, first, format]);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("list")]
    public async Task LeavesOutAListThatGitCannotRead(string file)
    {
        var (_, format) = CommitAndFormat();
        _repository.WriteFile("list", "0123456\n").Git("config", "blame.ignoreRevsFile", file);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        LineOwners(await BlameAsync(context, "HEAD", "a.txt"), 3).ShouldBe([format, format, format]);
    }

    /// <summary>git reads this list by itself since 2.98.</summary>
    [Fact]
    public async Task LeavesOutAListOfTheRepositoryThatGitCannotRead()
    {
        var (_, format) = CommitAndFormat();
        _repository.WriteFile(".git-blame-ignore-revs", format[..7] + "\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        LineOwners(await BlameAsync(context, "HEAD", "a.txt"), 3).ShouldBe([format, format, format]);
    }

    [Fact]
    public async Task FollowsARenameToTheCommitThatAddedTheLines()
    {
        _repository.WriteFile("src/util.ts", "export const a = 1;\nexport const b = 2;\nexport const c = 3;\n");
        var added = _repository.Commit("Add util");
        _repository.Git("mv", "src/util.ts", "src/helpers.ts");
        _repository.WriteFile("src/helpers.ts", "export const a = 1;\nexport const b = 20;\nexport const c = 3;\n");
        var renamed = _repository.Commit("Rename util to helpers");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var now = await BlameAsync(context, "HEAD", "src/helpers.ts");
        var rename = now.Select(chunk => chunk.Commit).Single(commit => commit?.Id == renamed)!;
        var before = await BlameAsync(context, rename.PreviousCommit!, rename.PreviousPath!);

        LineOwners(now, 3).ShouldBe([added, renamed, added]);
        now.Where(chunk => chunk.CommitId == added).ShouldAllBe(chunk => chunk.SourcePath == "src/util.ts");
        rename.PreviousCommit.ShouldBe(added);
        rename.PreviousPath.ShouldBe("src/util.ts");
        LineOwners(before, 3).ShouldBe([added, added, added]);
    }

    [Theory]
    [InlineData("a \"quoted\" name.txt")]
    [InlineData("a \"quoted\" 😀 name.txt")]
    [InlineData("tab\there.txt")]
    [InlineData("control\u0001char.txt")]
    [InlineData("žluťoučký kůň.txt")]
    public async Task ReadsPathsThatGitQuotes(string path)
    {
        _repository.WriteFile("blob.tmp", "line\n");
        var blob = _repository.Git("hash-object", "-w", "blob.tmp");
        _repository.DeleteFile("blob.tmp");
        _repository.Git("-c", "core.protectNTFS=false", "update-index", "--add", "--cacheinfo", $"100644,{blob},{path}");
        _repository.Git("-c", "core.protectNTFS=false", "commit", "--quiet", "-m", "Add a file with an unusual name");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var chunk = (await BlameAsync(context, "HEAD", path)).ShouldHaveSingleItem();

        chunk.SourcePath.ShouldBe(path);
        chunk.LineCount.ShouldBe(1);
    }

    [Fact]
    public async Task RefusesWhatIsNotAFileAtTheRevision()
    {
        _repository.WriteFile("src/app.ts", "app\n");
        var first = _repository.Commit("Initial");
        _repository.WriteFile("src/new.ts", "new\n");
        _repository.Commit("Add new");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<PathNotFoundException>(() => BlameService.ResolveAsync(context, "HEAD", "src", Token));
        await Should.ThrowAsync<PathNotFoundException>(() => BlameService.ResolveAsync(context, first, "src/new.ts", Token));
        await Should.ThrowAsync<RevisionNotFoundException>(() => BlameService.ResolveAsync(context, "no-such-branch", "src/app.ts", Token));
        await Should.ThrowAsync<InvalidRepositoryPathException>(() => BlameService.ResolveAsync(context, "HEAD", ".git/config", Token));
        (await BlameService.ResolveAsync(context, "HEAD~1", "src/app.ts", Token)).ShouldBe(first);
    }

    /// <summary>The second commit only indents the lines of the first one, and adds a third line.</summary>
    private (string First, string Format) CommitAndFormat()
    {
        _repository.WriteFile("a.txt", "one\ntwo\n");
        var first = _repository.Commit("Add two lines");
        _repository.WriteFile("a.txt", "  one\n  two\n  three\n");
        return (first, _repository.Commit("Indent"));
    }

    private static async Task<List<BlameChunk>> BlameAsync(RepositoryContext context, string revision, string path)
    {
        var commit = await BlameService.ResolveAsync(context, revision, path, Token);
        var chunks = new List<BlameChunk>();
        await foreach (var chunk in BlameService.StreamAsync(context, commit, path, Token))
        {
            chunks.Add(chunk);
        }

        return chunks;
    }

    /// <summary>The commit of each line; fails when a line is blamed twice or not at all.</summary>
    private static string[] LineOwners(IEnumerable<BlameChunk> chunks, int lineCount)
    {
        var owners = new string?[lineCount];
        foreach (var chunk in chunks)
        {
            for (var line = chunk.StartLine; line < chunk.StartLine + chunk.LineCount; line++)
            {
                owners[line - 1].ShouldBeNull($"line {line} is blamed twice");
                owners[line - 1] = chunk.CommitId;
            }
        }

        owners.ShouldAllBe(owner => owner != null);
        return [.. owners.Select(owner => owner!)];
    }

    private string CommitAs(Dictionary<string, string> environment, string message)
    {
        GitCli.Expect(_repository.Path, null, "add", "--all");
        GitCli.Expect(_repository.Path, environment, "commit", "--quiet", "--message", message);
        return _repository.Git("rev-parse", "HEAD");
    }
}
