using Burl.Core.Diff;
using Burl.Core.History;
using Burl.Core.Repositories;
using Burl.Testing;

namespace Burl.Core.Tests.History;

public sealed class CommitServiceTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly DirectoryInfo _keys = Directory.CreateTempSubdirectory("burl-keys-");

    public void Dispose()
    {
        _repository.Dispose();
        TestDirectory.Delete(_keys.FullName);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task NamesThePeopleAsTheMailmapDoes()
    {
        _repository.WriteFile(".mailmap", $"Carol Example <carol@example.com> <{GitCli.AuthorEmail}>\n");
        var commit = _repository.Commit("Initial");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var detail = await CommitService.GetAsync(context, commit, Token);

        (detail.Author.Name, detail.Author.Email).ShouldBe(("Carol Example", "carol@example.com"));
        (detail.Committer.Name, detail.Committer.Email).ShouldBe(("Carol Example", "carol@example.com"));
    }

    [Fact]
    public async Task ReadsTheHeaderAndTheWholeMessage()
    {
        _repository.WriteFile("a.txt", "one\n");
        var root = _repository.Commit("Initial");
        _repository.WriteFile("a.txt", "two\n");
        GitCli.Expect(_repository.Path, null, "add", "--all");
        GitCli.Expect(
            _repository.Path,
            new Dictionary<string, string>
            {
                ["GIT_AUTHOR_NAME"] = "Bob Example",
                ["GIT_AUTHOR_EMAIL"] = "bob@example.com",
                ["GIT_AUTHOR_DATE"] = "2024-03-01T14:30:00+05:30",
                ["GIT_COMMITTER_DATE"] = "2024-03-02T08:00:00-02:00",
            },
            "commit", "--quiet", "--message", "Žluťoučký kůň\n\nA body\nwith two lines.");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var commit = await CommitService.GetAsync(context, "HEAD", Token);

        commit.Id.ShouldBe(_repository.Git("rev-parse", "HEAD"));
        commit.Parents.ShouldBe([root]);
        commit.Author.ShouldBe(new Identity("Bob Example", "bob@example.com", DateTimeOffset.Parse("2024-03-01T14:30:00+05:30", System.Globalization.CultureInfo.InvariantCulture)));
        commit.Author.Date.Offset.ShouldBe(TimeSpan.FromMinutes(330));
        commit.Committer.Name.ShouldBe(_repository.Git("log", "-1", "--format=%cn"));
        commit.Committer.Date.Offset.ShouldBe(TimeSpan.FromHours(-2));
        commit.Message.ShouldBe(_repository.Git("log", "-1", "--format=%B") + "\n");
        commit.Signature.ShouldBe(new CommitSignature(SignatureStatus.None, null));
    }

    [Fact]
    public async Task ListsChangedFilesWithLineCounts()
    {
        _repository.WriteFile("keep.txt", "one\ntwo\nthree\nfour\nfive\nsix\n");
        _repository.WriteFile("gone.txt", "bye\n");
        _repository.WriteFile("old name.txt", "same content that is long enough to be detected as a rename\n");
        _repository.Commit("Initial");
        _repository.WriteFile("keep.txt", "one\nTWO\nthree\nfour\nfive\nsix\nseven\n");
        _repository.DeleteFile("gone.txt");
        _repository.Git("mv", "old name.txt", "new name.txt");
        _repository.WriteFile("image.bin", [0, 1, 2, 0, 3]);
        _repository.Commit("Change");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var commit = await CommitService.GetAsync(context, "HEAD", Token);

        commit.Files.ShouldBe(
        [
            new CommitFileChange(ChangeType.Deleted, "gone.txt", null, null, 0, 1),
            new CommitFileChange(ChangeType.Added, "image.bin", null, null, null, null),
            new CommitFileChange(ChangeType.Modified, "keep.txt", null, null, 2, 1),
            new CommitFileChange(ChangeType.Renamed, "new name.txt", "old name.txt", 100, 0, 0),
        ],
        ignoreOrder: true);
    }

    [Fact]
    public async Task RootCommitAddsEverything()
    {
        _repository.WriteFile("a.txt", "one\ntwo\n");
        _repository.Commit("Initial");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var commit = await CommitService.GetAsync(context, "HEAD", Token);

        commit.Parents.ShouldBeEmpty();
        commit.Files.ShouldBe([new CommitFileChange(ChangeType.Added, "a.txt", null, null, 2, 0)]);
    }

    [Fact]
    public async Task MergeIsComparedWithItsFirstParent()
    {
        _repository.WriteFile("a.txt", "one\n");
        _repository.Commit("Initial");
        _repository.Git("switch", "--quiet", "--create", "topic");
        _repository.WriteFile("topic.txt", "topic\n");
        _repository.Commit("Topic");
        _repository.Git("switch", "--quiet", "main");
        _repository.WriteFile("main.txt", "main\n");
        _repository.Commit("Main");
        _repository.Git("merge", "--quiet", "--no-edit", "topic");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var merge = await CommitService.GetAsync(context, "HEAD", Token);

        merge.Parents.Count.ShouldBe(2);
        merge.Files.ShouldBe([new CommitFileChange(ChangeType.Added, "topic.txt", null, null, 1, 0)]);
    }

    [Fact]
    public async Task VerifiesAnSshSignature()
    {
        var key = Path.Combine(_keys.FullName, "key");
        TestProgram.Expect(_keys.FullName, "ssh-keygen", "-q", "-t", "ed25519", "-N", string.Empty, "-C", "alice@example.com", "-f", key);
        var allowedSigners = Path.Combine(_keys.FullName, "allowed_signers");
        File.WriteAllText(allowedSigners, "alice@example.com " + File.ReadAllText(key + ".pub"));
        _repository.Git("config", "gpg.format", "ssh");
        _repository.Git("config", "user.signingkey", key + ".pub");
        _repository.Git("config", "gpg.ssh.allowedSignersFile", allowedSigners);
        _repository.WriteFile("a.txt", "one\n");
        GitCli.Expect(_repository.Path, null, "add", "--all");
        GitCli.Expect(_repository.Path, null, "commit", "--quiet", "--gpg-sign", "--message", "Signed");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var commit = await CommitService.GetAsync(context, "HEAD", Token);

        commit.Signature.Status.ShouldBe(SignatureStatus.Good);
        commit.Signature.Signer.ShouldBe("alice@example.com");
    }

    [Theory]
    [InlineData("no-such-branch")]
    [InlineData("--all")]
    public async Task UnknownRevisionIsNotFound(string revision)
    {
        _repository.WriteFile("a.txt", "one\n");
        _repository.Commit("Initial");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<RevisionNotFoundException>(() => CommitService.GetAsync(context, revision, Token));
    }
}
