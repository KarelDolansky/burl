using Burl.Core.Content;
using Burl.Core.Files;
using Burl.Core.Git;
using Burl.Core.History;
using Burl.Core.Repositories;
using Burl.Testing;
using Microsoft.Extensions.Options;

namespace Burl.Core.Tests.Content;

public sealed class SubmoduleContentTests : IDisposable
{
    private const string Path = "libs/my library";

    private readonly TestRepository _library = TestRepository.Create();
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly string _older;
    private readonly string _newer;

    public SubmoduleContentTests()
    {
        _library.WriteFile("lib.txt", "1\n");
        _older = _library.Commit("Older");
        _library.WriteFile("lib.txt", "2\n");
        _newer = _library.Commit("Newer");
        _repository.WriteFile("app.txt", "app\n");
        _repository.Commit("App");
        _repository.Git("-c", "protocol.file.allow=always", "submodule", "add", "--quiet", _library.Path, Path);
        _repository.Commit("Add the library");
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _repository.Dispose();
        _library.Dispose();
    }

    [Fact]
    public async Task ReadAsync_GivesTheCommitOfEverySide()
    {
        InSubmodule("checkout", "--quiet", _older);
        _repository.Git("add", Path);
        _repository.Commit("Go back");
        _repository.Git("rm", "--quiet", "--cached", ".gitmodules");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        ShouldBeAt(await ReadAsync(context, FileSide.WorkingTree), _older);
        InSubmodule("checkout", "--quiet", _newer);
        InSubmodule("rm", "--quiet", "lib.txt");

        ShouldBeAt(await ReadAsync(context, FileSide.Parse("HEAD~1")), _newer);
        ShouldBeAt(await ReadAsync(context, FileSide.Parse("HEAD")), _older);
        ShouldBeAt(await ReadAsync(context, FileSide.Index), _older);
        ShouldBeAt(await ReadAsync(context, FileSide.WorkingTree), _newer);
        (await ReadAsync(context, FileSide.Parse("HEAD~2"))).Kind.ShouldBe(ContentKind.Missing);
        (await ReadAsync(context, FileSide.ConflictHead)).Kind.ShouldBe(ContentKind.Missing);
    }

    [Fact]
    public async Task ReadAsync_GivesTheCommitsOfAConflict()
    {
        _repository.Git("switch", "--quiet", "--create", "topic");
        InSubmodule("checkout", "--quiet", _older);
        _repository.Git("add", Path);
        _repository.Commit("Go back");
        _repository.Git("switch", "--quiet", "main");
        InSubmodule("checkout", "--quiet", "-b", "other", _newer);
        InSubmodule("commit", "--quiet", "--allow-empty", "--message", "Inside");
        var inside = InSubmodule("rev-parse", "HEAD");
        _repository.Git("add", Path);
        _repository.Commit("Go on");
        _repository.TryGit("merge", "topic").ExitCode.ShouldNotBe(0);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        ShouldBeAt(await ReadAsync(context, FileSide.ConflictBase), _newer);
        ShouldBeAt(await ReadAsync(context, FileSide.ConflictHead), inside);
        ShouldBeAt(await ReadAsync(context, FileSide.ConflictIncoming), _older);
        ShouldBeAt(await ReadAsync(context, FileSide.WorkingTree), inside);

        InSubmodule("checkout", "--quiet", _older);
        ShouldBeAt(await ReadAsync(context, FileSide.WorkingTree), _older);
        Directory.Move(_repository.FullPath(Path), _repository.FullPath("elsewhere"));
        (await ReadAsync(context, FileSide.WorkingTree)).Kind.ShouldBe(ContentKind.Missing);
    }

    [Fact]
    public async Task ReadAsync_ADirectoryOfFilesOrARemovedSubmoduleIsMissing()
    {
        _repository.WriteFile("src/a.txt", "a\n");
        _repository.Commit("Add a");
        _repository.Git("rm", "--quiet", "--force", Path);
        Directory.CreateDirectory(_repository.FullPath(Path));
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await ReadAsync(context, FileSide.WorkingTree)).Kind.ShouldBe(ContentKind.Missing);
        (await ReadAsync(context, FileSide.WorkingTree, "src")).Kind.ShouldBe(ContentKind.Missing);
        (await ReadAsync(context, FileSide.Index, "src")).Kind.ShouldBe(ContentKind.Missing);
        (await ReadAsync(context, FileSide.Parse("HEAD"), "src")).Kind.ShouldBe(ContentKind.Missing);
    }

    [Fact]
    public async Task StreamFileHistoryAsync_ListsTheCommitsThatMovedTheSubmodule()
    {
        InSubmodule("checkout", "--quiet", _older);
        _repository.Git("add", Path);
        var moved = _repository.Commit("Go back");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var submodule = await TreeService.ResolveFileOrSubmoduleAsync(context, "HEAD", Path, Token);
        var history = await FileHistoryService.StreamFileHistoryAsync(context, submodule, 0, 100, Token).ToListAsync(Token);

        history.Select(revision => revision.Commit.Subject).ShouldBe(["Go back", "Add the library"]);
        history[0].Commit.Id.ShouldBe(moved);
        await Should.ThrowAsync<PathNotFoundException>(() => TreeService.ResolveFileAsync(context, "HEAD", Path, Token));
    }

    private static void ShouldBeAt(FileContent content, string commit) =>
        content.ShouldBe(new FileContent(ContentKind.Submodule, 0, SubmoduleCommit: commit));

    private static Task<FileContent> ReadAsync(RepositoryContext context, FileSide side, string path = Path) =>
        new FileContentReader(Options.Create(new ContentOptions()), Options.Create(new GitOptions()))
            .ReadAsync(context, side, path, full: false, encoding: null, Token);

    private string InSubmodule(params string[] arguments) =>
        GitCli.Expect(_repository.FullPath(Path), null, ["-c", "user.name=Alice Example", "-c", "user.email=alice@example.com", .. arguments]);
}
