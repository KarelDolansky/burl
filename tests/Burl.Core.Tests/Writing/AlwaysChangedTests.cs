using System.Globalization;
using System.Text;
using Burl.Core.Operations;
using Burl.Core.Staging;
using Burl.Core.Stashes;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Writing;
using Burl.Testing;

namespace Burl.Core.Tests.Writing;

/// <summary>git takes some files for changed right after it has written them, and then does not bring a stash back.</summary>
public sealed class AlwaysChangedTests : IDisposable
{
    private const string Code = "one\r\ntwo\r\nthree\r\nfour\r\nfive\r\n";
    private const string Changed = "ONE\r\ntwo\r\nthree\r\nfour\r\nfive\r\nsix\r\n";
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);

    private static readonly Dictionary<string, string> Contents = new()
    {
        ["crlf"] = "one\r\ntwo\r\n",
        ["mixed"] = "one\r\ntwo\n",
        ["lf"] = "one\ntwo\n",
        ["cr"] = "one\rtwo\r",
        ["none"] = "one",
        ["empty"] = "",
        ["binary"] = "\0one\r\ntwo\n",
        ["ident"] = "$Id: 1234567$\n",
        ["latin"] = "\u00e9\n",
        ["identcrlf"] = "$Id: 1234567$\r\n",
        ["idcrlf"] = "$Id$\r\n",
        ["latincrlf"] = "\u00e9\r\ntwo\n",
        ["utf16"] = "\u00ff\u00feo\0\r\0\n\0",
    };

    private static readonly string[] Attributes =
    [
        "text", "text eol=lf", "text eol=crlf", "eol=lf", "eol=crlf", "text=auto", "text=auto eol=crlf", "text=input", "-text", "-text eol=crlf",
        "binary", "crlf", "-crlf", "crlf=input", "text=other", "!text", "text filter=none", "text working-tree-encoding=ISO-8859-1",
        "text working-tree-encoding=UTF-16", "-text working-tree-encoding=UTF-16", "-text working-tree-encoding=UTF-16LE-BOM", "-working-tree-encoding",
        "ident", "-ident", "text ident", "filter=up", "filter=up text", "filter=down", "filter=down text=auto", "filter=none -text",
        "text=auto working-tree-encoding=UTF-16", "text=auto eol=lf working-tree-encoding=UTF-16LE-BOM", "text=auto working-tree-encoding=ISO-8859-1",
        "text=auto filter=up", "text=auto ident", "-text filter=dos", "text=auto filter=dos", "filter=dos", "text filter=dos",
        "filter=unix", "text=auto filter=unix", "working-tree-encoding=UTF-16",
    ];

    private readonly TestRepository _repository = TestRepository.Create();

    /// <summary>The repository has two files with CR LF, and later somebody added a <c>.gitattributes</c> that calls them text.</summary>
    public AlwaysChangedTests()
    {
        _repository.Git("config", "user.name", "Alice Example");
        _repository.Git("config", "user.email", "alice@example.com");
        _repository.Git("config", "core.autocrlf", "false");
        _repository.WriteFile("a.cs", Code).WriteFile("b.cs", Code).WriteFile("readme.md", "readme\n").Commit("First");
        _repository.Git("switch", "--quiet", "--create", "topic");
        _repository.WriteFile("topic.md", "topic\n").Commit("Topic");
        _repository.Git("switch", "--quiet", "main");
        CommitAttributes("*.cs text\n");
    }

    public void Dispose() => _repository.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Read(string path) => File.ReadAllText(_repository.FullPath(path));

    /// <summary>git shows in a copy of the repository which files are changed after it has written them.</summary>
    [Theory]
    [InlineData]
    [InlineData("core.autocrlf=true")]
    [InlineData("core.autocrlf=input", "core.eol=crlf")]
    public async Task AStash_IsRefusedWhenGitCouldNotBringItBack(params string[] settings)
    {
        _repository.Git("rm", "--quiet", "--force", "a.cs", "b.cs");
        string[] files = [.. Enumerable.Range(0, Attributes.Length).SelectMany(i => Contents.Keys.Select(name => $"{i}-{name}"))];
        foreach (var file in files)
        {
            _repository.WriteFile(file, Encoding.Latin1.GetBytes(Contents[file.Split('-')[1]]));
        }

        _repository.Commit("Contents");
        CommitAttributes(string.Concat(Attributes.Select((attributes, i) => $"{i}-* {attributes}\n")));
        foreach (var setting in settings)
        {
            _repository.Git(["config", .. setting.Split('=')]);
        }

        _repository.Git("config", "filter.up.clean", "tr a-z A-Z");
        _repository.Git("config", "filter.up.smudge", "tr A-Z a-z");
        _repository.Git("config", "filter.dos.clean", "tr -d '\\r'");
        _repository.Git("config", "filter.dos.smudge", "cat");
        _repository.Git("config", "filter.unix.smudge", "tr -d '\\r'");
        _repository.Git("config", "filter.down.smudge", "tr a-z A-Z");
        _repository.Git("config", "filter.down.clean", "tr A-Z a-z");
        foreach (var file in files)
        {
            _repository.WriteFile(file, Encoding.Unicode.Preamble.ToArray().Concat(Encoding.Unicode.GetBytes("1234")).ToArray());
        }

        var changed = ChangedAfterAReset();

        changed.ShouldNotBeEmpty();
        var failure = await Should.ThrowAsync<AlwaysChangedException>(() => StashAsync());

        // git keeps the CR LF of these, which nothing tells apart from a filter that takes them away.
        var uncertain = files.Where(file => Attributes[int.Parse(file.Split('-')[0], CultureInfo.InvariantCulture)].StartsWith("filter=down", StringComparison.Ordinal)
            && Contents[file.Split('-')[1]].Contains("\r\n", StringComparison.Ordinal));
        failure.IsStashKept.ShouldBeFalse();
        failure.Paths.Except(uncertain).ShouldBe(changed.Except(uncertain), ignoreOrder: true);
        changed.Except(failure.Paths).ShouldBeEmpty();
        _repository.Git("stash", "list").ShouldBeEmpty();

        (await StashAsync([.. files.Except(failure.Paths)])).ShouldBeTrue();
        (await PopAsync()).Conflicts.ShouldBeFalse();
    }

    [Fact]
    public async Task AStash_IsRefusedForAFileThatGitLfsShouldHave()
    {
        _repository.WriteFile("raw.bin", "raw").WriteFile("empty.bin", "").CommitLfsFile("stored.bin", "stored");
        CommitAttributes("*.bin filter=lfs -text\n");
        _repository.WriteFile("raw.bin", "mine").WriteFile("stored.bin", "mine").WriteFile("empty.bin", "mine");
        (await StashAsync()).ShouldBeTrue();
        await PopAsync();
        _repository.WriteFile(".git/pointer", LfsFile.PointerTo("mine"));
        _repository.Git("config", "filter.lfs.clean", "cat .git/pointer");

        (await Should.ThrowAsync<AlwaysChangedException>(() => StashAsync())).Paths.ShouldBe(["raw.bin"]);

        (await StashAsync("stored.bin", "empty.bin")).ShouldBeTrue();
    }

    [Fact]
    public async Task AttributesThatTheStashTakesAway_DoNotMatter()
    {
        Assert.SkipWhen(InstalledGit.Version < new Core.Git.GitVersion(2, 43, 0), "Older git reads only the attributes of the working tree.");
        _repository.WriteFile("new.txt", Code).Commit("New");
        _repository.WriteFile(".gitattributes", "*.cs -text\n*.txt text\n").WriteFile("new.txt", Changed);

        (await StashAsync(".gitattributes", "new.txt")).ShouldBeTrue();
        (await PopAsync()).Conflicts.ShouldBeFalse();

        Read("new.txt").ReplaceLineEndings("\n").ShouldBe(Changed.ReplaceLineEndings("\n"));
    }

    /// <summary>git writes the file with the attributes that it takes away then, and expands <c>$Id$</c> for good.</summary>
    [Theory]
    [InlineData("*.md ident\n")]
    [InlineData("*.md eol=crlf\n")]
    public async Task AStashOfSomeFiles_DoesNotTakeAttributesThatChangeTheOthers(string attributes)
    {
        Assert.SkipWhen(InstalledGit.Version < new Core.Git.GitVersion(2, 43, 0), "Older git reads only the attributes of the working tree.");
        _repository.WriteFile("id.md", "one\n$Id$\n").Commit("Id");
        _repository.WriteFile(".gitattributes", attributes).WriteFile("id.md", "mine\n$Id$\n");

        var failure = await Should.ThrowAsync<PathNotStashableException>(() => StashAsync(".gitattributes", "id.md"));

        failure.Message.ShouldStartWith("Cannot stash id.md: ");
        _repository.Git("stash", "list").ShouldBeEmpty();
        Read("id.md").ShouldBe("mine\n$Id$\n");

        (await StashAsync()).ShouldBeTrue();
        _repository.Git("status", "--porcelain").ShouldBeEmpty();
        (await PopAsync()).Conflicts.ShouldBeFalse();
        Read("id.md").ShouldStartWith("mine");
    }

    /// <summary>git compares the file with the attributes of the working tree again after the stash.</summary>
    [Theory]
    [InlineData("changed", false)]
    [InlineData("untracked", false)]
    [InlineData("untracked", true)]
    [InlineData("ignored", true)]
    public async Task AttributesThatStay_Count(string kind, bool stashesAll)
    {
        _repository.Git("rm", "--quiet", "--cached", ".gitattributes");
        _repository.WriteFile(".gitignore", kind == "ignored" ? ".gitattributes\n" : "*.log\n").Git("add", ".gitignore");
        _repository.Git("commit", "--quiet", "--message", "No attributes");
        if (kind == "changed")
        {
            CommitAttributes("*.md -text\n");
        }

        _repository.WriteFile(".gitattributes", "*.cs text\n").WriteFile("a.cs", Changed);

        (await Should.ThrowAsync<AlwaysChangedException>(() => stashesAll ? StashAsync() : StashAsync("a.cs"))).Paths.ShouldContain("a.cs");

        _repository.Git("stash", "list").ShouldBeEmpty();
        Read("a.cs").ShouldBe(Changed);
    }

    [Theory]
    [InlineData("merge")]
    [InlineData("rebase")]
    public async Task ChangesThatGitPutsAsideItself_AreCheckedToo(string operation)
    {
        _repository.Git("config", $"{operation}.autoStash", "true");
        _repository.WriteFile("a.cs", Changed).WriteFile("readme.md", "mine\n");
        Touch("b.cs");
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var failure = await Should.ThrowAsync<AlwaysChangedException>(() => operation == "merge"
            ? OperationService.MergeAsync(Writers.Create(), repository, "main", "refs/heads/topic", Timeout, Token)
            : OperationService.RebaseAsync(Writers.Create(), repository, "main", "refs/heads/topic", Timeout, Token));

        failure.Paths.ShouldBe(["a.cs", "b.cs"]);
        failure.Message.ShouldContain("Commit them first, then try again.");
        Read("a.cs").ShouldBe(Changed);
        Read("readme.md").ShouldBe("mine\n");
        _repository.Git("log", "-1", "--format=%s").ShouldBe("Attributes");
    }

    [Fact]
    public async Task AStashThatGitDoesNotBringBack_IsAppliedOnceTheFilesAreCommitted()
    {
        _repository.WriteFile("a.cs", Changed).WriteFile("readme.md", "mine\n");
        Touch("b.cs");
        _repository.Git("stash", "push", "--quiet");
        Touch("a.cs");
        Touch("b.cs");

        var failure = await Should.ThrowAsync<AlwaysChangedException>(PopAsync);

        failure.IsStashKept.ShouldBeTrue();
        failure.Paths.ShouldBe(["a.cs", "b.cs"]);
        _repository.Git("stash", "list").ShouldNotBeEmpty();
        Read("readme.md").ShouldBe("readme\n");

        _repository.Git("commit", "--quiet", "--all", "--message", "Line endings");
        (await PopAsync()).Conflicts.ShouldBeFalse();

        Read("a.cs").ReplaceLineEndings("\n").ShouldBe(Changed.ReplaceLineEndings("\n"));
        Read("readme.md").ShouldBe("mine\n");
        _repository.Git("stash", "list").ShouldBeEmpty();
    }

    [Fact]
    public async Task AFileThatTheUserChanged_IsNamedByGit()
    {
        _repository.WriteFile("a.cs", Changed).WriteFile("readme.md", "stashed\n");
        _repository.Git("stash", "push", "--quiet", "--", "readme.md");
        _repository.WriteFile("readme.md", "mine\n");

        (await Should.ThrowAsync<GitRefusedException>(PopAsync)).Output.ShouldContain("readme.md");
    }

    [Fact]
    public async Task ADiscard_NamesTheFilesThatStayChanged()
    {
        using var backups = new TestBackups();
        _repository.WriteFile("a.cs", Changed).WriteFile("readme.md", "mine\n").WriteFile("new.cs", Code);
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var result = await DiscardService.DiscardAsync(
            Writers.Create(), backups.Store, repository, ["a.cs", "readme.md", "new.cs"], withoutBackup: false, Token);

        result.Paths.ShouldBe(["a.cs", "readme.md", "new.cs"], ignoreOrder: true);
        result.StillChanged.ShouldBe(["a.cs"]);
        Read("a.cs").ReplaceLineEndings("\n").ShouldBe(Code.ReplaceLineEndings("\n"));
        Touch("a.cs");
        _repository.Git("status", "--porcelain").ShouldContain(" M a.cs");
    }

    /// <summary>Leaves the other files as the repository has them.</summary>
    private void CommitAttributes(string attributes)
    {
        _repository.WriteFile(".gitattributes", attributes).Git("add", ".gitattributes");
        _repository.Git("commit", "--quiet", "--message", "Attributes");
    }

    /// <summary>git compares the content of a file whose time does not match the index.</summary>
    private void Touch(string file) => File.SetLastWriteTimeUtc(_repository.FullPath(file), new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));

    private List<string> ChangedAfterAReset()
    {
        using var copy = _repository.Copy();
        copy.Git("reset", "--quiet", "--hard");
        foreach (var file in Directory.EnumerateFiles(copy.Path))
        {
            File.SetLastWriteTimeUtc(file, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        }

        return [.. copy.Git("status", "--porcelain", "-z").Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(entry => entry[3..])];
    }

    private async Task<bool> StashAsync(params string[] files)
    {
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        return files.Length == 0
            ? await StashWriteService.PushAsync(Writers.CreateTrusting(), repository, null, includeUntracked: false, evenIfFiltered: false, Token)
            : await StashWriteService.PushPathsAsync(Writers.CreateTrusting(), repository, null, files, evenIfFiltered: false, Token);
    }

    private async Task<StashApplyResult> PopAsync()
    {
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        return await StashWriteService.ApplyAsync(
            Writers.CreateTrusting(), repository, _repository.Git("rev-parse", "stash@{0}"), pop: true, restoreIndex: false, Token);
    }
}
