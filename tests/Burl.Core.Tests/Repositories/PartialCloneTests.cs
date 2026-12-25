using Burl.Core.Content;
using Burl.Core.Files;
using Burl.Core.Git;
using Burl.Core.Repositories;
using Burl.Testing;
using Microsoft.Extensions.Options;

namespace Burl.Core.Tests.Repositories;

/// <summary>A blob-less clone of a local repository: old blobs exist in history but not in the clone.</summary>
public sealed class PartialCloneTests : IDisposable
{
    private static readonly Dictionary<string, string> NoLazyFetch = new() { ["GIT_NO_LAZY_FETCH"] = "1" };

    private readonly TestRepository _source = TestRepository.Create();
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("burl-partial-");
    private readonly string _clone;
    private readonly string _oldBlob;

    public PartialCloneTests()
    {
        _source.Git("config", "uploadpack.allowFilter", "true");
        _source.Git("config", "uploadpack.allowAnySHA1InWant", "true");
        _source.WriteFile("a.txt", "one\n");
        _source.Commit("One");
        _source.WriteFile("a.txt", "two\n");
        _source.Commit("Two");
        _oldBlob = _source.Git("rev-parse", "HEAD~1:a.txt").Trim();
        GitCli.Expect(_directory.FullName, null, "clone", "--quiet", "--filter=blob:none", new Uri(_source.Path).AbsoluteUri, "clone");
        _clone = Path.Combine(_directory.FullName, "clone");
    }

    public void Dispose()
    {
        _source.Dispose();
        foreach (var file in Directory.EnumerateFiles(_directory.FullName, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        _directory.Delete(recursive: true);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ReadingAMissingBlobReportsItWithoutDownloadingIt()
    {
        IsPresentInClone(_oldBlob).ShouldBeFalse();
        await using var context = await Infrastructure.Repositories.OpenAsync(_clone);

        var old = await CreateReader().ReadAsync(context, FileSide.Parse("HEAD~1"), "a.txt", full: false, encoding: null, Token);
        var current = await CreateReader().ReadAsync(context, FileSide.Parse("HEAD"), "a.txt", full: false, encoding: null, Token);
        var absent = await CreateReader().ReadAsync(context, FileSide.Parse("HEAD"), "no-such-file.txt", full: false, encoding: null, Token);

        context.IsPartialClone.ShouldBeTrue();
        old.Kind.ShouldBe(ContentKind.NotDownloaded);
        current.Text.ShouldBe("two\n");
        absent.Kind.ShouldBe(ContentKind.Missing);

        IsPresentInClone(_oldBlob).ShouldBeFalse();

        // Control: plain git downloads it from the promisor remote, so the assertion above is meaningful.
        GitCli.Run(_clone, null, "cat-file", "-e", _oldBlob).ExitCode.ShouldBe(0);
        IsPresentInClone(_oldBlob).ShouldBeTrue();
    }

    [Fact]
    public async Task ListsTheFilesOfACommitWhoseBlobsAreNotHere()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_clone);

        var old = await TreeService.ListAsync(context, "HEAD~1", "", Token);
        var file = await TreeService.ResolveFileAsync(context, "HEAD~1", "a.txt", Token);

        old.Entries.ShouldBe([new TreeEntry("a.txt", "a.txt", TreeEntryKind.File, _oldBlob, Size: null)]);
        file.Entry.ObjectId.ShouldBe(_oldBlob);
    }

    [Fact]
    public async Task RemovedPromisorRemoteStillOpensAndReads()
    {
        _source.Dispose();
        await using var context = await Infrastructure.Repositories.OpenAsync(_clone);

        var status = await StatusService.GetStatusAsync(context, Token);
        var old = await CreateReader().ReadAsync(context, FileSide.Parse("HEAD~1"), "a.txt", full: false, encoding: null, Token);

        status.Changes.ShouldBe(new ChangeCounts(0, 0, 0, 0));
        old.Kind.ShouldBe(ContentKind.NotDownloaded);
    }

    [Fact]
    public async Task PromisorSettingFollowsTheLastDefinition()
    {
        var config = await RepositoryConfig.ReadAsync(Infrastructure.Runners.Create(), _clone, Token);
        RepositoryConfig.IsPartialClone(config).ShouldBeTrue();

        GitCli.Expect(_clone, null, "config", "--add", "remote.origin.promisor", "false");
        config = await RepositoryConfig.ReadAsync(Infrastructure.Runners.Create(), _clone, Token);

        RepositoryConfig.IsPartialClone(config).ShouldBeFalse();
        RepositoryConfig.IsPartialClone(await RepositoryConfig.ReadAsync(Infrastructure.Runners.Create(), _source.Path, Token)).ShouldBeFalse();
    }

    [Fact]
    public async Task PromisorRemotes_AreInTheOrderGitAsksThem()
    {
        foreach (var remote in new[] { "backup", "off", "mirror.example" })
        {
            GitCli.Expect(_clone, null, "config", $"remote.{remote}.promisor", remote == "off" ? "false" : "true");
        }

        GitCli.Expect(_clone, null, "config", "extensions.partialClone", "origin");

        var config = await RepositoryConfig.ReadAsync(Infrastructure.Runners.Create(), _clone, Token);

        RepositoryConfig.PromisorRemotes(config).ShouldBe(["backup", "mirror.example", "origin"]);
    }

    [Fact]
    public void GitWithoutNoLazyFetchCannotReadAPartialClone()
    {
        Should.Throw<UnsupportedRepositoryException>(() => RepositoryOpener.EnsureReadable(true, new GitCapabilities(new GitVersion(2, 43, 0))))
            .Message.ShouldContain("2.44");
        Should.NotThrow(() => RepositoryOpener.EnsureReadable(true, new GitCapabilities(new GitVersion(2, 44, 0))));
        Should.NotThrow(() => RepositoryOpener.EnsureReadable(false, new GitCapabilities(new GitVersion(2, 30, 0))));
    }

    private bool IsPresentInClone(string objectId) =>
        GitCli.Run(_clone, NoLazyFetch, "cat-file", "-e", objectId).ExitCode == 0;

    private static FileContentReader CreateReader() =>
        new(Options.Create(new ContentOptions()), Options.Create(new GitOptions()));
}
