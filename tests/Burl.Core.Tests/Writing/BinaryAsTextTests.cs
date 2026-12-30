using System.Text;
using Burl.Core.Git;
using Burl.Core.Operations;
using Burl.Core.Staging;
using Burl.Core.Stashes;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Writing;
using Burl.Testing;

namespace Burl.Core.Tests.Writing;

/// <summary>git converts the line endings of a binary file that <c>.gitattributes</c> calls text, and only warns of it.</summary>
public sealed class BinaryAsTextTests : IDisposable
{
    private const string Text = "one\r\ntwo\nthree\rfour\u001a";
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);
    private static readonly byte[] Image = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x0D, 0x0A, 1, 0x0A];

    private static readonly Dictionary<string, byte[]> Binaries = new()
    {
        ["image"] = Image,
        ["feeds"] = [0, 1, 0x0A, 2, 0x0A],
        ["none"] = [0, 1, 0x0D, 2],
        ["late"] = [.. Enumerable.Repeat((byte)'a', 100_000), 0x0A, 0x0D, 0x0A, 0],
        ["controls"] = [1, 2, 3, 0x0D, 0x0A, 4, 0x0A],
        ["utf16"] = [0xFF, 0xFE, (byte)'a', 0, 0x0D, 0, 0x0A, 0, 0x0D, 0x0A],
    };

    private const string WideText = "text working-tree-encoding=UTF-16";

    private static readonly string[] Attributes =
    [
        "text", "text eol=lf", "text eol=crlf", "eol=lf", "eol=crlf", "text=auto", "text=auto eol=crlf", "text=input", "-text", "-text eol=crlf",
        "binary", "crlf", "-crlf", "crlf=input", "text=other", "!text", "text filter=none", "text -working-tree-encoding",
        "text working-tree-encoding=UTF-8", "text working-tree-encoding=ISO-8859-1", WideText,
    ];

    private readonly TestRepository _repository = TestRepository.Create();

    public BinaryAsTextTests()
    {
        _repository.Git("config", "user.name", "Alice Example");
        _repository.Git("config", "user.email", "alice@example.com");
        _repository.WriteFile("a.txt", "a\n").WriteFile("logo.png", [0]).Commit("First");
        _repository.Git("switch", "--quiet", "--create", "topic");
        _repository.WriteFile("topic.txt", "topic\n").Commit("Topic");
        _repository.Git("switch", "--quiet", "main");
        _repository.WriteFile(".gitattributes", "* text\n").Commit("Attributes");
    }

    public void Dispose() => _repository.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private byte[] Read(string path) => File.ReadAllBytes(_repository.FullPath(path));

    /// <summary>git shows in a copy of the repository which files it damages.</summary>
    [Theory]
    [InlineData]
    [InlineData("core.autocrlf=true")]
    [InlineData("core.autocrlf=input", "core.eol=crlf")]
    [InlineData("core.autocrlf=false", "core.eol=crlf")]
    [InlineData("core.autocrlf=true", "core.eol=lf")]
    [InlineData("core.eol=lf", "core.safecrlf=false")]
    public async Task AStash_IsRefusedForTheFilesThatGitWouldDamage(params string[] settings)
    {
        foreach (var setting in settings)
        {
            _repository.Git(["config", .. setting.Split('=')]);
        }

        _repository.WriteFile(".gitattributes", string.Concat(Attributes.Select((attributes, i) => $"{i}-* {attributes}\n"))).Commit("Every attribute");
        foreach (var i in Enumerable.Range(0, Attributes.Length))
        {
            if (Attributes[i] == WideText)
            {
                _repository.WriteFile($"{i}-text", [.. Encoding.Unicode.Preamble, .. Encoding.Unicode.GetBytes(Text)]);
                continue;
            }

            _repository.WriteFile($"{i}-text", Text);
            foreach (var (name, content) in Binaries)
            {
                _repository.WriteFile($"{i}-{name}", content);
            }
        }

        var damaged = StashWithGit();

        damaged.ShouldNotBeEmpty();
        var failure = await Should.ThrowAsync<BinaryAsTextException>(StashAsync);

        failure.Damage.ShouldBe(BinaryDamage.Prevented);
        failure.Paths.ShouldBe(damaged, ignoreOrder: true);
        _repository.Git("stash", "list").ShouldBeEmpty();
        Read("0-image").ShouldBe(Image);
    }

    [Theory]
    [InlineData("* text", "logo.png")]
    [InlineData("* text eol=crlf", "new logo.png")]
    public async Task AFileThatIsMarkedAsBinary_ComesBackAsItWas(string attributes, string file)
    {
        _repository.WriteFile(".gitattributes", attributes + "\n").Commit("Attributes of all files");
        _repository.WriteFile(file, Image);
        var failure = await Should.ThrowAsync<BinaryAsTextException>(StashAsync);
        failure.Message.ShouldContain("'*.png -text'");
        Read(file).ShouldBe(Image);

        _repository.WriteFile(".gitattributes", attributes + "\n*.png -text\n");
        if (file != "logo.png" && !new GitCapabilities(InstalledGit.Version).StashWritesUntrackedLast)
        {
            await Should.ThrowAsync<PathNotStashableException>(StashAsync);
            _repository.Git("commit", "--quiet", "--all", "--message", "Images");
        }

        (await StashAsync()).ShouldBeTrue();
        File.Exists(_repository.FullPath("new logo.png")).ShouldBeFalse();
        await PopAsync();

        Read(file).ShouldBe(Image);
        _repository.Git("stash", "list").ShouldBeEmpty();
    }

    [Fact]
    public async Task AStashThatGitDamagesWhenItComesBack_IsKept()
    {
        _repository.WriteFile(".gitattributes", "*.png -text\n").Commit("Images");
        _repository.WriteFile("logo.png", Image).WriteFile("new logo.png", Image).WriteFile("a.txt", "mine\n");
        (await StashAsync()).ShouldBeTrue();
        _repository.WriteFile(".gitattributes", "* text eol=crlf\n").Commit("All files are text");

        var failure = await Should.ThrowAsync<BinaryAsTextException>(PopAsync);

        failure.Damage.ShouldBe(BinaryDamage.StashApplied);
        failure.Paths.ShouldBe(["logo.png", "new logo.png"]);
        Read("logo.png").ShouldNotBe(Image);
        _repository.Git("rev-parse", "stash@{0}:logo.png", "stash@{0}^3:new logo.png").Split('\n', StringSplitOptions.TrimEntries).ShouldBe([IdOf(Image), IdOf(Image)]);

        _repository.Git("checkout", "--quiet", "--", ".");
        _repository.DeleteFile("new logo.png").WriteFile(".gitattributes", "* text eol=crlf\n*.png -text\n").Commit("Images again");
        (await PopAsync()).Conflicts.ShouldBeFalse();
        Read("logo.png").ShouldBe(Image);
        Read("new logo.png").ShouldBe(Image);
        _repository.Git("stash", "list").ShouldBeEmpty();
    }

    [Theory]
    [InlineData("*.dat -text", false)]
    [InlineData("*.dat working-tree-encoding=ISO-8859-1", false)]
    [InlineData("*.dat text eol=lf", false)]
    [InlineData("*.dat text eol=crlf", true)]
    public async Task AFileThatGitMerges_IsDamagedOnlyWhenItConvertsTheLineFeeds(string attributes, bool isDamaged)
    {
        const string Lines = "1\u0001\u0002\u0003\n2\u0001\u0002\u0003\n3\u0001\u0002\u0003\n4\u0001\u0002\u0003\n";
        _repository.WriteFile("log.dat", Lines).Commit("Log");
        _repository.WriteFile("log.dat", Lines + "mine\u0001\n");
        _repository.Git("stash", "push", "--quiet");
        _repository.WriteFile("log.dat", "theirs\u0001\n" + Lines).Commit("Their line");
        _repository.WriteFile(".gitattributes", attributes + "\n").Commit("Attributes of the log");
        var merged = "theirs\u0001\n" + Lines + "mine\u0001\n";

        if (isDamaged)
        {
            (await Should.ThrowAsync<BinaryAsTextException>(PopAsync)).Paths.ShouldBe(["log.dat"]);
            File.ReadAllText(_repository.FullPath("log.dat")).ShouldBe(merged.ReplaceLineEndings("\r\n"));
            _repository.Git("stash", "list").ShouldNotBeEmpty();
            return;
        }

        (await PopAsync()).Conflicts.ShouldBeFalse();
        File.ReadAllText(_repository.FullPath("log.dat")).ShouldBe(merged);
        _repository.Git("stash", "list").ShouldBeEmpty();
    }

    [Fact]
    public async Task AFileThatLosesItsCarriageReturnsInAMerge_IsDamaged()
    {
        const string Lines = "1\u0001\u0002\u0003\r\n2\u0001\u0002\u0003\r\n3\u0001\u0002\u0003\r\n4\u0001\u0002\u0003\r\n";
        _repository.WriteFile(".gitattributes", "*.dat -text\n").WriteFile("log.dat", Lines).Commit("Log");
        _repository.WriteFile("log.dat", Lines + "mine\u0001\r\n");
        _repository.Git("stash", "push", "--quiet");
        _repository.WriteFile(".gitattributes", "*.dat text eol=lf\n").WriteFile("log.dat", "theirs\u0001\r\n" + Lines).Commit("The log is text");

        (await Should.ThrowAsync<BinaryAsTextException>(PopAsync)).Paths.ShouldBe(["log.dat"]);
        File.ReadAllText(_repository.FullPath("log.dat")).ShouldNotContain("\r");
        _repository.Git("stash", "list").ShouldNotBeEmpty();
    }

    /// <summary>git brings the untracked <c>.gitattributes</c> back only after the image.</summary>
    [Fact]
    public async Task AnImageThatOnlyNewAttributesProtect_IsNotStashed()
    {
        Assert.SkipWhen(InstalledGit.Version < new GitVersion(2, 43, 0), "Older git reads only the attributes of the working tree.");
        _repository.WriteFile("img/logo.png", [0]).Commit("Images");
        _repository.WriteFile("img/.gitattributes", "* -text\n").WriteFile("img/logo.png", Image);

        (await Should.ThrowAsync<BinaryAsTextException>(StashAsync)).Paths.ShouldBe(["img/logo.png"]);

        Read("img/logo.png").ShouldBe(Image);
        _repository.Git("stash", "list").ShouldBeEmpty();
        _repository.Git("add", "img/.gitattributes");
        _repository.Git("commit", "--quiet", "--message", "Attributes");
        (await StashAsync()).ShouldBeTrue();
        (await PopAsync()).Conflicts.ShouldBeFalse();
        Read("img/logo.png").ShouldBe(Image);
    }

    [Fact]
    public async Task AStashOfOtherFiles_IsMade()
    {
        _repository.WriteFile("logo.png", Image).WriteFile("a.txt", "mine\r\n");
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await StashWriteService.PushPathsAsync(Writers.Create(), repository, null, ["a.txt"], evenIfFiltered: false, Token)).ShouldBeTrue();

        Read("logo.png").ShouldBe(Image);
    }

    /// <summary>git copies what is staged in other files into the stash, but leaves them alone when it comes back.</summary>
    [Fact]
    public async Task AStashOfOtherFiles_ComesBackBesideAStagedFileWithOtherBytes()
    {
        _repository.WriteFile(".gitattributes", "* text eol=crlf\n").WriteFile("logo.png", "one\0\r\n").Commit("All files are text");
        _repository.WriteFile("logo.png", Image);
        _repository.Git("add", "logo.png");
        _repository.WriteFile("a.txt", "mine\r\n");
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        (await StashWriteService.PushPathsAsync(Writers.Create(), repository, null, ["a.txt"], evenIfFiltered: false, Token)).ShouldBeTrue();
        _repository.Git("rev-parse", "stash@{0}:logo.png").ShouldNotBe(IdOf(Image));

        (await PopAsync()).Conflicts.ShouldBeFalse();

        Read("logo.png").ShouldBe(Image);
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("mine\r\n");
        _repository.Git("stash", "list").ShouldBeEmpty();
    }

    [Fact]
    public async Task AFilterThatChangesTheFileFirst_IsNoReasonToRefuse()
    {
        _repository.Git("config", "filter.printable.clean", "tr -cd 'A-Z'");
        _repository.WriteFile(".gitattributes", "* text\n*.png filter=printable\n").WriteFile("logo.png", "LOGO").Commit("Filter");
        _repository.WriteFile("logo.png", Image);
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await StashWriteService.PushAsync(Writers.CreateTrusting(), repository, null, includeUntracked: true, evenIfFiltered: true, Token)).ShouldBeTrue();
    }

    [Theory]
    [InlineData("merge", "merge.autoStash=true")]
    [InlineData("rebase", "rebase.autoStash=true")]
    [InlineData("merge", null)]
    public async Task ChangesThatGitPutsAsideItself_AreCheckedToo(string operation, string? setting)
    {
        Assert.SkipWhen(setting is null && InstalledGit.Version < new GitVersion(2, 38, 0), "Older git does not reset the files of a merge that it gives up.");
        if (setting is not null)
        {
            _repository.Git(["config", .. setting.Split('=')]);
        }

        _repository.Git("config", "core.safecrlf", "false");
        _repository.WriteFile("logo.png", Image);
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var failure = await Should.ThrowAsync<BinaryAsTextException>(() => operation == "merge"
            ? OperationService.MergeAsync(Writers.Create(), repository, "main", "refs/heads/topic", Timeout, Token)
            : OperationService.RebaseAsync(Writers.Create(), repository, "main", "refs/heads/topic", Timeout, Token));

        failure.Paths.ShouldBe(["logo.png"]);
        Read("logo.png").ShouldBe(Image);
        _repository.Git("log", "-1", "--format=%s").ShouldBe("Attributes");
        _repository.Git("status", "--porcelain").ShouldBe(" M logo.png");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("core.safecrlf=false")]
    public async Task StagedFilesWithOtherBytes_AreNamed(string? setting)
    {
        if (setting is not null)
        {
            _repository.Git(["config", .. setting.Split('=')]);
        }

        _repository.WriteFile("logo.png", Image).WriteFile("it's new.png", Image).WriteFile("a.txt", "mine\r\n");
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        string[] files = ["a.txt", "it's new.png", "logo.png"];

        var failure = await Should.ThrowAsync<StagedOtherwiseException>(() => StagingService.StageAsync(Writers.Create(), repository, files, Token));

        failure.Converted.ShouldBe(["it's new.png", "logo.png"]);
        failure.Links.ShouldBeEmpty();
        _repository.Git("diff", "--cached", "--name-only", "-z").Split('\0', StringSplitOptions.RemoveEmptyEntries).ShouldBe(files);
        Read("logo.png").ShouldBe(Image);

        _repository.WriteFile(".gitattributes", "* text\n*.png -text\n");
        await StagingService.UnstageAsync(Writers.Create(), repository, files, Token);
        await StagingService.StageAsync(Writers.Create(), repository, files, Token);

        _repository.Git("rev-parse", ":logo.png", ":it's new.png").Split('\n', StringSplitOptions.TrimEntries).ShouldBe([IdOf(Image), IdOf(Image)]);
    }

    /// <summary>Stashes everything with git and brings it back.</summary>
    /// <returns>The binary files that have other bytes then.</returns>
    private List<string> StashWithGit()
    {
        using var copy = _repository.Copy();
        copy.Git("stash", "push", "--quiet", "--include-untracked");
        copy.Git("stash", "pop", "--quiet");
        return
        [
            .. from i in Enumerable.Range(0, Attributes.Length)
               from binary in Binaries
               let file = $"{i}-{binary.Key}"
               where File.Exists(copy.FullPath(file)) && !File.ReadAllBytes(copy.FullPath(file)).AsSpan().SequenceEqual(binary.Value)
               select file,
        ];
    }

    /// <summary>The id of a blob with these bytes.</summary>
    private string IdOf(byte[] content)
    {
        _repository.WriteFile(".git/content", content);
        return _repository.Git("hash-object", "--no-filters", ".git/content");
    }

    private async Task<StashApplyResult> PopAsync()
    {
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        return await StashWriteService.ApplyAsync(Writers.Create(), repository, _repository.Git("rev-parse", "stash@{0}"), pop: true, restoreIndex: false, Token);
    }

    private async Task<bool> StashAsync()
    {
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        return await StashWriteService.PushAsync(Writers.Create(), repository, null, includeUntracked: true, evenIfFiltered: false, Token);
    }
}
