using Burl.Core.History;
using Burl.Testing;

namespace Burl.Core.Tests.History;

public sealed class AuthorServiceTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();

    public void Dispose() => _repository.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task UnbornRepositoryHasNoAuthors()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await AuthorService.ListAsync(context, Token)).All.ShouldBeEmpty();
    }

    [Fact]
    public async Task CountsAuthorsOnAllRefsByEmailAndNamesTheConfiguredUser()
    {
        _repository.WriteFile("a.txt", "1\n");
        _repository.Commit("One");
        _repository.Git("switch", "--quiet", "--create", "topic");
        CommitAs("Bob Example", "bob@example.com", "b.txt");
        CommitAs("Robert Example", "BOB@example.com", "c.txt");
        _repository.Git("switch", "--quiet", "main");
        _repository.Git("config", "user.email", "alice@example.com");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var authors = await AuthorService.ListAsync(context, Token);

        authors.All.ShouldBe(
        [
            new Author("BOB@example.com", "Robert Example", "BOB@example.com", 2),
            new Author(GitCli.AuthorEmail, GitCli.AuthorName, GitCli.AuthorEmail, 1),
        ]);
        authors.Me.ShouldBe("alice@example.com");
    }

    [Fact]
    public async Task AMailmapJoinsTheAddressesOfOnePerson()
    {
        CommitAs("bob", "bob@old.example", "a.txt");
        CommitAs("Bob Example", "bob@example.com", "b.txt");
        _repository.WriteFile(".mailmap", "Bob Example <bob@example.com> <bob@old.example>\n").Commit("Mailmap");
        _repository.Git("config", "user.email", "BOB@old.example");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var authors = await AuthorService.ListAsync(context, Token);

        authors.All.ShouldBe(
        [
            new Author("bob@example.com", "Bob Example", "bob@example.com", 2),
            new Author(GitCli.AuthorEmail, GitCli.AuthorName, GitCli.AuthorEmail, 1),
        ]);
        authors.Me.ShouldBe("bob@example.com");
    }

    [Fact]
    public async Task AuthorsWithoutAnEmailAreToldApartByNameAndCanBeAskedFor()
    {
        CommitAs("fred", string.Empty, "a.txt");
        CommitAs("joe", string.Empty, "b.txt");
        CommitAs("Fred", string.Empty, "c.txt");
        CommitAs("fred joe", string.Empty, "d.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var authors = await AuthorService.ListAsync(context, Token);

        authors.All.ShouldBe(
        [
            new Author("Fred <>", "Fred", string.Empty, 2),
            new Author("fred joe <>", "fred joe", string.Empty, 1),
            new Author("joe <>", "joe", string.Empty, 1),
        ]);
        foreach (var author in authors.All)
        {
            var query = new LogQuery { Authors = [author.Id] };
            var page = await HistoryService.GetLogAsync(context, query, new HistoryOptions(), new HistoryCache(), Token);
            page.Commits.Count.ShouldBe(author.Commits);
            page.Commits.ShouldAllBe(commit => string.Equals(commit.AuthorName, author.Name, StringComparison.OrdinalIgnoreCase));
        }
    }

    private void CommitAs(string name, string email, string file)
    {
        _repository.WriteFile(file, "1\n");
        GitCli.Expect(_repository.Path, null, "add", "--all");
        GitCli.Expect(
            _repository.Path,
            new Dictionary<string, string> { ["GIT_AUTHOR_NAME"] = name, ["GIT_AUTHOR_EMAIL"] = email },
            "commit", "--quiet", "--message", file);
    }
}
