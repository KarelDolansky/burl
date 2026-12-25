using Burl.Core.Content;
using Burl.Core.Git;
using Burl.Core.Models;
using Burl.Core.Repositories;
using Burl.Testing;
using Microsoft.Extensions.Options;

namespace Burl.Core.Tests.Repositories;

/// <summary>Repository shapes from section 6 that the other tests do not build.</summary>
public sealed class EdgeCaseRepositoryTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("burl-edge-");
    private readonly FileContentReader _reader = new(Options.Create(new ContentOptions()), Options.Create(new GitOptions()));

    public void Dispose()
    {
        _repository.Dispose();
        foreach (var file in Directory.EnumerateFiles(_directory.FullName, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        _directory.Delete(recursive: true);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ShallowCloneReadsWhatItHasAndReportsTheRestAsMissing()
    {
        _repository.WriteFile("a.txt", "one\n");
        _repository.Commit("One");
        _repository.WriteFile("a.txt", "two\n");
        _repository.Commit("Two");
        GitCli.Expect(_directory.FullName, null, "clone", "--quiet", "--depth", "1", new Uri(_repository.Path).AbsoluteUri, "shallow");
        await using var context = await Infrastructure.Repositories.OpenAsync(Path.Combine(_directory.FullName, "shallow"));

        var status = await StatusService.GetStatusAsync(context, Token);
        var head = await ReadAsync(context, "HEAD", "a.txt");
        var beyond = await ReadAsync(context, "HEAD~1", "a.txt");

        status.Branch.Head.ShouldBe("main");
        head.Text.ShouldBe("two\n");
        beyond.Kind.ShouldBe(ContentKind.Missing);
    }

    [Fact]
    public async Task UninitialisedSubmoduleIsCleanAndItsGitlinkIsNoFile()
    {
        using var library = TestRepository.Create();
        library.WriteFile("lib.txt", "lib\n");
        library.Commit("Library");
        _repository.WriteFile("a.txt", "a\n");
        _repository.Git("-c", "protocol.file.allow=always", "submodule", "add", "--quiet", library.Path, "libs/library");
        _repository.Commit("Add submodule");
        GitCli.Expect(_directory.FullName, null, "clone", "--quiet", _repository.Path, "super");
        var super = Path.Combine(_directory.FullName, "super");
        await using var context = await Infrastructure.Repositories.OpenAsync(super);

        var status = await StatusService.GetStatusAsync(context, Token);
        var gitlink = await ReadAsync(context, "HEAD", "libs/library");

        Directory.EnumerateFileSystemEntries(Path.Combine(super, "libs", "library")).ShouldBeEmpty();
        status.Entries.ShouldBeEmpty();
        gitlink.ShouldBe(new FileContent(ContentKind.Submodule, 0, SubmoduleCommit: library.Git("rev-parse", "HEAD")));
    }

    [Fact]
    public async Task NamesWithQuotesAndSpacesArriveUnquoted()
    {
        // '"' cannot be in a Windows file name, but other systems commit such names: they come as index entries.
        const string name = "docs/say \"hi\" now.txt";
        _repository.WriteFile("content.txt", "hi\n");
        var blob = _repository.Git("hash-object", "-w", "content.txt").Trim();
        _repository.Git("-c", "core.protectNTFS=false", "update-index", "--add", "--cacheinfo", $"100644,{blob},{name}");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var status = await StatusService.GetStatusAsync(context, Token);
        var tracked = await FileListService.ListTrackedAsync(context, Token).ToListAsync(Token);
        var content = await ReadAsync(context, "index", name);

        status.Entries.ShouldContain(e => e.Path == name && e.Index == FileChange.Added && e.Worktree == FileChange.Deleted);
        tracked.ShouldContain(name);
        content.Text.ShouldBe("hi\n");
    }

    [Fact]
    public async Task PathsLongerThan260CharactersAreRead()
    {
        var directory = string.Join('/', Enumerable.Repeat("a-rather-long-directory-name", 10));
        var path = directory + "/file.txt";
        (_repository.Path.Length + path.Length).ShouldBeGreaterThan(300);
        _repository.WriteFile(path, "deep\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var untracked = await FileListService.ListUntrackedAsync(context, "a-rather-long-directory-name", Token);
        var content = await ReadAsync(context, "worktree", path);
        _repository.Git("-c", "core.longpaths=true", "add", "--", path);
        var staged = await ReadAsync(context, "index", path);

        untracked.ShouldBe([path]);
        content.Text.ShouldBe("deep\n");
        staged.Text.ShouldBe("deep\n");
    }

    private Task<FileContent> ReadAsync(RepositoryContext context, string side, string path) =>
        _reader.ReadAsync(context, FileSide.Parse(side), path, full: false, encoding: null, Token);
}
