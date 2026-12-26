using Burl.Core.Operations;
using Burl.Core.Stashes;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Writing;
using Burl.Testing;

namespace Burl.Core.Tests.Writing;

/// <summary>A filter can leave out a part of a file, and git then brings a stash back without it.</summary>
public sealed class FilteredAwayTests : IDisposable
{
    private const string Notebook = "code 1\noutput: 1\n";
    private const string Changed = "code 2\noutput: 2\n";
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);

    private readonly TestRepository _repository = TestRepository.Create();

    public FilteredAwayTests()
    {
        _repository.Git("config", "user.name", "Alice Example");
        _repository.Git("config", "user.email", "alice@example.com");
        _repository.Git("config", "filter.strip.clean", "sed /^output/d");
        _repository.Git("config", "filter.strip.smudge", "cat");
        _repository.Git("config", "filter.swap.clean", "tr ab ba");
        _repository.Git("config", "filter.swap.smudge", "tr ab ba");
        _repository.Git("config", "core.autocrlf", "false");
        _repository.WriteFile(".gitattributes", "*.nb filter=strip\n*.swap filter=swap\n*.crlf filter=swap text eol=crlf\n");
        _repository.WriteFile("a.nb", Notebook).WriteFile("b.nb", Notebook).WriteFile("c.swap", "ab\n").WriteFile("d.crlf", "ab\r\n").WriteFile("readme.md", "readme\n").Commit("First");
        _repository.Git("switch", "--quiet", "--create", "topic");
        _repository.WriteFile("topic.md", "topic\n").Commit("Topic");
        _repository.Git("switch", "--quiet", "main");
        _repository.WriteFile("main.md", "main\n").Commit("Main");
    }

    public void Dispose() => _repository.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AStash_IsRefusedUntilTheUserAgrees(bool ofSomeFiles)
    {
        _repository.WriteFile("a.nb", Changed).WriteFile("new dir/n.nb", Changed).WriteFile("readme.md", "mine\n");
        string[] files = ofSomeFiles ? ["a.nb", "new dir/"] : [];

        var failure = await Should.ThrowAsync<FilteredAwayException>(() => StashAsync(evenIfFiltered: false, files));

        failure.Paths.ShouldBe(["a.nb", "new dir/n.nb"]);
        failure.Message.ShouldContain("The stash would bring them back without that.");
        _repository.Git("stash", "list").ShouldBeEmpty();
        Read("a.nb").ShouldBe(Changed);
        Read("new dir/n.nb").ShouldBe(Changed);

        (await StashAsync(evenIfFiltered: true, files)).ShouldBeTrue();
        _repository.Git("stash", "pop", "--quiet");
        Read("a.nb").ShouldBe("code 2\n");
    }

    [Fact]
    public async Task FilesThatComeBackAsTheyAre_AreStashed()
    {
        _repository.WriteFile("b.nb", "code 1\noutput: 9\n");
        _repository.WriteFile("a.nb", "code 3\n").WriteFile("c.swap", "aabb\nc").WriteFile("d.crlf", "bb\nab\r\n").WriteFile("readme.md", "output\n").DeleteFile("main.md");

        (await StashAsync(evenIfFiltered: false)).ShouldBeTrue();

        Read("b.nb").ShouldBe("code 1\noutput: 9\n");
        _repository.Git("stash", "pop", "--quiet");
        Read("a.nb").ShouldBe("code 3\n");
        Read("c.swap").ShouldBe("aabb\nc");
        Read("d.crlf").ShouldBe("bb\r\nab\r\n");
        File.Exists(_repository.FullPath("main.md")).ShouldBeFalse();
    }

    [Fact]
    public async Task AFileThatWasOnlyTakenOutOfTheIndex_IsComparedOnce()
    {
        _repository.Git("rm", "--quiet", "--cached", "a.nb", "c.swap");

        (await Should.ThrowAsync<FilteredAwayException>(() => StashAsync(evenIfFiltered: false))).Paths.ShouldBe(["a.nb"]);
        _repository.Git("add", "a.nb");
        (await StashAsync(evenIfFiltered: false)).ShouldBeTrue();

        _repository.Git("status", "--porcelain").ShouldBeEmpty();
        _repository.Git("show", "stash@{0}^3:c.swap").ShouldBe("ba");
    }

    [Fact]
    public async Task ALongFile_IsComparedToItsEnd()
    {
        var code = string.Concat(Enumerable.Range(1, 40_000).Select(line => $"code {line}\n"));
        _repository.WriteFile("a.nb", code + "output: 1\n").WriteFile("b.nb", code).WriteFile("c.swap", code + "ab");

        (await Should.ThrowAsync<FilteredAwayException>(() => StashAsync(evenIfFiltered: false))).Paths.ShouldBe(["a.nb"]);
    }

    /// <summary>git before 2.98 takes a file of another size for changed, and sets it back.</summary>
    [Fact]
    public async Task AFileThatDiffersOnlyInWhatIsLeftOut_KeepsIt()
    {
        const string LongerOutput = "code 1\noutput: other\n";
        _repository.WriteFile("b.nb", LongerOutput).WriteFile("readme.md", "mine\n");

        try
        {
            (await StashAsync(evenIfFiltered: false)).ShouldBeTrue();
        }
        catch (FilteredAwayException failure)
        {
            InstalledGit.Version.ShouldBeLessThan(new Core.Git.GitVersion(2, 98, 0));
            failure.Paths.ShouldBe(["b.nb"]);
        }

        Read("b.nb").ShouldBe(LongerOutput);
    }

    [Fact]
    public async Task AStagedFileWithTheContentOfHeadInTheFolder_IsNotTakenForUnchanged()
    {
        _repository.WriteFile("a.nb", "code 2\n").Git("add", "a.nb");
        _repository.WriteFile("a.nb", "code 1\noutput: 2\n");

        (await Should.ThrowAsync<FilteredAwayException>(() => StashAsync(evenIfFiltered: false))).Paths.ShouldBe(["a.nb"]);

        Read("a.nb").ShouldBe("code 1\noutput: 2\n");
    }

    [Theory]
    [InlineData("merge")]
    [InlineData("rebase")]
    public async Task ChangesThatGitPutsAsideItself_AreCheckedToo(string operation)
    {
        _repository.Git("config", $"{operation}.autoStash", "true");
        _repository.WriteFile("a.nb", Changed).WriteFile("readme.md", "mine\n");
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var failure = await Should.ThrowAsync<FilteredAwayException>(() => RunAsync());

        failure.Paths.ShouldBe(["a.nb"]);
        failure.Message.ShouldContain("Stash or commit your changes first, then try again.");
        Read("a.nb").ShouldBe(Changed);
        _repository.Git("log", "-1", "--format=%s").ShouldBe("Main");

        _repository.Git("restore", "a.nb");
        await RunAsync();
        Read("readme.md").ShouldBe("mine\n");
        Read("topic.md").ShouldBe("topic\n");

        Task RunAsync() => operation == "merge"
            ? OperationService.MergeAsync(Writers.CreateTrusting(), repository, "main", "refs/heads/topic", Timeout, Token)
            : OperationService.RebaseAsync(Writers.CreateTrusting(), repository, "main", "refs/heads/topic", Timeout, Token);
    }

    private string Read(string path) => File.ReadAllText(_repository.FullPath(path));

    private async Task<bool> StashAsync(bool evenIfFiltered, params string[] files)
    {
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        return files.Length == 0
            ? await StashWriteService.PushAsync(Writers.CreateTrusting(), repository, null, includeUntracked: true, evenIfFiltered, Token)
            : await StashWriteService.PushPathsAsync(Writers.CreateTrusting(), repository, null, files, evenIfFiltered, Token);
    }
}
