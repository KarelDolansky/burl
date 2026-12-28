using System.Text;
using Burl.Core.Git;
using Burl.Core.Stashes;
using Burl.Core.Tests.Infrastructure;
using Burl.Testing;

namespace Burl.Core.Tests.Writing;

/// <summary>git stores the files of a stash by one <c>.gitattributes</c>, and may bring them back by another one.</summary>
public sealed class StashedAttributesTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();

    public StashedAttributesTests()
    {
        _repository.Git("config", "user.name", "Alice Example");
        _repository.Git("config", "user.email", "alice@example.com");
        _repository.Git("config", "core.autocrlf", "false");
        _repository.Git("config", "filter.swap.clean", "tr ab ba");
        _repository.Git("config", "filter.swap.smudge", "tr ab ba");
    }

    public void Dispose() => _repository.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public static TheoryData<string, AttributesFile, string> Cases => new(
        from line in new[] { "*.txt filter=swap", "*.txt working-tree-encoding=UTF-16", "*.txt -filter", "*.txt filter=unknown", "*.md filter=swap" }
        from state in Enum.GetValues<AttributesFile>()
        from file in new[] { "tracked.txt", "new.txt" }
        select (line, state, file));

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task AStash_IsRefusedWhenTheFileWouldComeBackConverted(string line, AttributesFile state, string file)
    {
        // The iconv of git decides which byte comes first.
        var wide = OperatingSystem.IsLinux() ? Encoding.Unicode : Encoding.BigEndianUnicode;
        var content = line.Contains("UTF-16", StringComparison.Ordinal) ? [.. wide.Preamble, .. wide.GetBytes("aab\n")] : "aab\n"u8.ToArray();
        _repository.WriteFile("lib/tracked.txt", "x\n").WriteFile("readme.md", "readme\n");
        if (state is AttributesFile.Changed or AttributesFile.ChangedAndStaged)
        {
            _repository.WriteFile("lib/.gitattributes", "*.cs text\n");
        }

        _repository.Commit("First");
        _repository.WriteFile("lib/.gitattributes", line + "\n");
        if (state is AttributesFile.Staged or AttributesFile.ChangedAndStaged)
        {
            _repository.Git("add", "lib/.gitattributes");
        }

        _repository.WriteFile("lib/" + file, content).WriteFile("readme.md", "mine\n").WriteFile("other/new.txt", "ab\n");
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var isConverted = line is "*.txt filter=swap" or "*.txt working-tree-encoding=UTF-16";
        var isOld = !new GitCapabilities(InstalledGit.Version).StashWritesUntrackedLast;
        var isRefused = file == "tracked.txt" ? state == AttributesFile.Untracked && isConverted : state != AttributesFile.Untracked && isOld;

        if (isRefused)
        {
            var failure = await Should.ThrowAsync<PathNotStashableException>(StashAsync);
            failure.Message.ShouldStartWith($"Cannot stash lib/{file}: ");
            _repository.Git("stash", "list").ShouldBeEmpty();
            Read().ShouldBe(content);
            _repository.Git("add", "lib/.gitattributes");
            if (isOld)
            {
                _repository.Git("commit", "--quiet", "--message", "Attributes", "--", "lib/.gitattributes");
            }
        }

        (await StashAsync()).ShouldBeTrue();
        Read().ShouldNotBe(content);
        (await StashWriteService.ApplyAsync(Writers.CreateTrusting(), repository, _repository.Git("rev-parse", "stash@{0}"), pop: true, restoreIndex: true, Token))
            .Conflicts.ShouldBeFalse();
        Read().ShouldBe(content);
        File.ReadAllText(_repository.FullPath("other/new.txt")).ShouldBe("ab\n");
        _repository.Git("stash", "list").ShouldBeEmpty();

        byte[] Read() => File.Exists(_repository.FullPath("lib/" + file)) ? File.ReadAllBytes(_repository.FullPath("lib/" + file)) : [];
        Task<bool> StashAsync() => StashWriteService.PushAsync(Writers.CreateTrusting(), repository, null, includeUntracked: true, evenIfFiltered: false, Token);
    }

    /// <summary>Older git restores the staged part first, and then takes the files for changed.</summary>
    [Fact]
    public async Task ANewStagedAttributesFile_ComesBackAtLeastWithoutTheIndex()
    {
        _repository.WriteFile("a.txt", "one\r\n").WriteFile("b.txt", "one\r\n").Commit("First");
        _repository.WriteFile(".gitattributes", "*.txt eol=crlf\n").WriteFile("a.txt", "a\r\n").WriteFile("b.txt", "b\r\n").Git("add", ".gitattributes", "b.txt");
        _repository.Git("stash", "push", "--quiet");
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        if (!repository.Capabilities.StashMergesIndex)
        {
            (await Should.ThrowAsync<StashIndexConflictException>(() => PopAsync(restoreIndex: true))).Output.ShouldContain("b.txt");
            _repository.Git("status", "--porcelain").ShouldBeEmpty();
        }

        (await PopAsync(repository.Capabilities.StashMergesIndex)).Conflicts.ShouldBeFalse();

        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("a\r\n");
        File.ReadAllText(_repository.FullPath("b.txt")).ShouldBe("b\r\n");

        Task<StashApplyResult> PopAsync(bool restoreIndex) =>
            StashWriteService.ApplyAsync(Writers.CreateTrusting(), repository, _repository.Git("rev-parse", "stash@{0}"), pop: true, restoreIndex, Token);
    }

    public enum AttributesFile
    {
        Untracked,
        Staged,
        Changed,
        ChangedAndStaged,
    }
}
