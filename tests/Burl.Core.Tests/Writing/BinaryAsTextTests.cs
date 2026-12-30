using System.Text;
using Burl.Core.Git;
using Burl.Core.Operations;
using Burl.Core.Repositories;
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
    private static readonly GitVersion FirstWithAttributesOfCommits = new(2, 43, 0);
    private static readonly byte[] Feeds = [0, 7, 0x0A, 8, 0x0A, 9, 0];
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

    public static TheoryData<string, string> Steps { get; } = new()
    {
        { "rebase", "abort" },
        { "rebase", "continue" },
        { "rebase", "skip" },
        { "rebase --apply", "abort" },
        { "rebase --apply", "continue" },
        { "merge", "abort" },
        { "merge", "commit" },
    };

    /// <summary>The changes were put aside while git would have brought them back as they were.</summary>
    [Theory]
    [MemberData(nameof(Steps))]
    public async Task AStepThatWouldDamageChangesThatGitPutAside_IsRefused(string operation, string step)
    {
        StopWithImageAside(operation);
        _repository.Git("config", "core.autocrlf", "true");
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var head = _repository.Git("rev-parse", "HEAD");

        var failure = await Should.ThrowAsync<BinaryAsTextException>(() => EndAsync(step, repository));

        failure.Damage.ShouldBe(BinaryDamage.Prevented);
        failure.Paths.ShouldBe(["logo.png"]);
        failure.Message.ShouldContain("Add a line such as '*.png -text' to .git/info/attributes, then try again.");
        (await StatusService.DetectOperationAsync(repository, Token)).ShouldNotBeNull();
        _repository.Git("rev-parse", "HEAD").ShouldBe(head);
        Read("logo.png").ShouldBe([0]);
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("resolved\n");

        _repository.WriteFile(".git/info/attributes", "*.png -text\n");
        await EndAsync(step, repository);

        Read("logo.png").ShouldBe(Feeds);
        (await StatusService.DetectOperationAsync(repository, Token)).ShouldBeNull();
        _repository.Git("stash", "list").ShouldBeEmpty();
    }

    /// <summary>Contents that are not read into memory are looked at too.</summary>
    [Fact]
    public async Task ABigFileThatWouldComeBackDamaged_IsNamed()
    {
        byte[] big = [0, .. Enumerable.Repeat((byte)'a', 200_000), 0x0A, 1];
        StopWithImageAside("rebase", big);
        _repository.Git("config", "core.autocrlf", "true");
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path, gitOptions: new GitOptions { MaxObjectBytes = 1000 });

        var failure = await Should.ThrowAsync<BinaryAsTextException>(() => EndAsync("abort", repository));

        failure.Damage.ShouldBe(BinaryDamage.Prevented);
        failure.Paths.ShouldBe(["logo.png"]);

        _repository.Git("config", "core.autocrlf", "false");
        await EndAsync("abort", repository);

        Read("logo.png").ShouldBe(big);
    }

    [Theory]
    [MemberData(nameof(Steps))]
    public async Task AStepWithTheSettingsFromBefore_BringsTheChangesBack(string operation, string step)
    {
        StopWithImageAside(operation);
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await EndAsync(step, repository);

        Read("logo.png").ShouldBe(Feeds);
        _repository.Git("stash", "list").ShouldBeEmpty();
    }

    /// <summary>The attributes come with the commits. An older git cannot read them, so the damage is found afterwards.</summary>
    [Theory]
    [InlineData("merge")]
    [InlineData("rebase")]
    public async Task CommitsWithAttributesThatWouldDamageTheChanges_AreNotTaken(string operation)
    {
        PrepareCommitsWithAttributes(operation);
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var failure = await Should.ThrowAsync<BinaryAsTextException>(() => StartAsync(operation, repository));

        failure.Paths.ShouldBe(["logo.png"]);
        if (InstalledGit.Version < FirstWithAttributesOfCommits)
        {
            failure.Damage.ShouldBe(BinaryDamage.BroughtBack);
            _repository.Git("rev-parse", "stash@{0}:logo.png").ShouldBe(IdOf(Feeds));
            return;
        }

        failure.Damage.ShouldBe(BinaryDamage.Prevented);
        Read("logo.png").ShouldBe(Feeds);
        _repository.Git("log", "-1", "--format=%s").ShouldBe("Mine");
        _repository.Git("stash", "list").ShouldBeEmpty();
    }

    /// <summary>A hook adds the attributes, which nobody can know before the write.</summary>
    [Theory]
    [InlineData("merge")]
    [InlineData("rebase")]
    public async Task ChangesThatCameBackDamaged_AreInAStashToo(string operation)
    {
        PrepareCommitsWithAttributes(operation);
        _repository.Git("switch", "--quiet", "attributes");
        _repository.Git("rm", "--quiet", ".gitattributes");
        _repository.Git("commit", "--quiet", "--message", "No attributes");
        _repository.Git("switch", "--quiet", "main");
        _repository.WriteHook(operation == "merge" ? "post-merge" : "post-rewrite", "#!/bin/sh\nmkdir -p .git/info\necho '* text' > .git/info/attributes\n");
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var failure = await Should.ThrowAsync<BinaryAsTextException>(() => StartAsync(operation, repository));

        failure.Damage.ShouldBe(BinaryDamage.BroughtBack);
        failure.Paths.ShouldBe(["logo.png"]);
        failure.Message.ShouldContain("The newest stash, 'autostash', has the changes as they were.");
        Read("logo.png").ShouldNotBe(Feeds);
        _repository.Git("stash", "list").ShouldEndWith("autostash");
        _repository.Git("rev-parse", "stash@{0}:logo.png").ShouldBe(IdOf(Feeds));
        (await StatusService.DetectOperationAsync(repository, Token)).ShouldBeNull();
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

    /// <summary>
    /// Stops at a conflict, resolved now, while the changes of <c>logo.png</c> are put aside. <c>.gitattributes</c> calls the file text,
    /// but the settings leave line feeds alone.
    /// </summary>
    private void StopWithImageAside(string operation, byte[]? image = null)
    {
        _repository.Git("config", "core.autocrlf", "false");
        _repository.Git("config", "core.eol", "lf");
        _repository.WriteFile("a.txt", "ours\n").Commit("Ours");
        _repository.Git("switch", "--quiet", "topic");
        _repository.WriteFile("a.txt", "theirs\n").Commit("Theirs");
        _repository.Git("switch", "--quiet", "main");
        _repository.WriteFile("logo.png", image ?? Feeds);
        var command = operation.Split(' ');
        _repository.TryGit(["-c", $"{command[0]}.autoStash=true", .. command, "topic"]).ExitCode.ShouldBe(1);
        Read("logo.png").ShouldBe([0]);
        _repository.WriteFile("a.txt", "resolved\n");
        _repository.Git("add", "a.txt");
    }

    /// <summary>The branch <c>attributes</c> calls all files text, and <c>main</c> has a commit of its own and a changed <c>logo.png</c>.</summary>
    private void PrepareCommitsWithAttributes(string operation)
    {
        _repository.Git("config", "core.autocrlf", "true");
        _repository.Git("config", operation + ".autoStash", "true");
        _repository.Git("switch", "--quiet", "--create", "attributes", "main~1");
        _repository.WriteFile(".gitattributes", "* text\n").Commit("Attributes");
        _repository.Git("switch", "--quiet", "--force-create", "main", "main~1");
        _repository.WriteFile("mine.txt", "mine\r\n").Commit("Mine");
        _repository.WriteFile("logo.png", Feeds);
    }

    private static Task<OperationOutcome> StartAsync(string operation, RepositoryContext repository) => operation == "merge"
        ? OperationService.MergeAsync(Writers.CreateTrusting(), repository, "main", "refs/heads/attributes", Timeout, Token)
        : OperationService.RebaseAsync(Writers.CreateTrusting(), repository, "main", "refs/heads/attributes", Timeout, Token);

    private static async Task EndAsync(string step, RepositoryContext repository)
    {
        using var backups = new TestBackups();
        await (step switch
        {
            "abort" => OperationSteps.AbortAsync(Writers.Create(), backups.Store, repository, withoutBackup: false, Token),
            "continue" => OperationSteps.ContinueAsync(Writers.Create(), repository, Timeout, Token),
            "skip" => OperationSteps.SkipAsync(Writers.Create(), backups.Store, repository, withoutBackup: false, Timeout, Token),
            _ => OperationSteps.CommitAsync(Writers.Create(), repository, "main", "Merge", Timeout, Token),
        });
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
