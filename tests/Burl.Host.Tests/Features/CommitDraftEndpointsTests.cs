using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Burl.Host.Features.Repositories;
using Burl.Host.Hosting;
using Burl.Host.Tests.Infrastructure;
using Burl.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Burl.Host.Tests.Features;

public sealed class CommitDraftEndpointsTests : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly string _stateDirectory = Directory.CreateTempSubdirectory("burl-drafts-").FullName;
    private readonly TestRepository _repository = TestRepository.Create();
    private CommitDraftStore? _store;

    public CommitDraftEndpointsTests() => _repository.WriteFile("a.txt", "a\n").Commit("Initial");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string DraftDirectory => Path.Combine(_stateDirectory, "commit-drafts");

    public void Dispose()
    {
        _repository.Dispose();
        TestDirectory.Delete(_stateDirectory);
    }

    [Fact]
    public async Task A_message_and_its_amendment_survive_a_restart()
    {
        var draft = new CommitDraft("Přidá „úvod“ 👋\n\nBody\n", new CommitAmendment(new string('a', 40), Fills: false, "Initial"));
        await RunSessionAsync(async client => await SaveAsync(client, await OpenAsync(client, _repository.Path), draft));

        await RunSessionAsync(async client => (await GetAsync(client, await OpenAsync(client, _repository.Path))).ShouldBe(draft));
    }

    [Fact]
    public async Task Without_a_message_nothing_is_saved()
    {
        await RunSessionAsync(async client =>
        {
            var id = await OpenAsync(client, _repository.Path);
            (await GetAsync(client, id)).ShouldBe(CommitDraft.None);
            await SaveAsync(client, id, CommitDraft.None);
            Directory.Exists(DraftDirectory).ShouldBeFalse();

            await SaveAsync(client, id, new CommitDraft("Draft", null));
            Directory.GetFiles(DraftDirectory).ShouldHaveSingleItem();
            await SaveAsync(client, id, CommitDraft.None);

            Directory.GetFiles(DraftDirectory).ShouldBeEmpty();
            (await GetAsync(client, id)).ShouldBe(CommitDraft.None);
        });
    }

    [Fact]
    public async Task A_worktree_has_its_own_message_and_nothing_is_written_to_the_repository()
    {
        var worktree = Path.Combine(_stateDirectory, "worktree");
        _repository.Git("worktree", "add", "--quiet", "-b", "other", worktree);
        var before = Directory.GetFiles(_repository.Path, "*", SearchOption.AllDirectories);
        await RunSessionAsync(async client =>
        {
            var main = await OpenAsync(client, _repository.Path);
            var other = await OpenAsync(client, worktree);

            await SaveAsync(client, main, new CommitDraft("Main", null));
            (await GetAsync(client, other)).ShouldBe(CommitDraft.None);
            await SaveAsync(client, other, new CommitDraft("Other", null));

            (await GetAsync(client, main)).Message.ShouldBe("Main");
            (await GetAsync(client, other)).Message.ShouldBe("Other");
        });
        Directory.GetFiles(_repository.Path, "*", SearchOption.AllDirectories).ShouldBe(before, ignoreOrder: true);
    }

    [Fact]
    public async Task Saves_at_the_same_time_leave_one_whole_message()
    {
        await RunSessionAsync(async client =>
        {
            var id = await OpenAsync(client, _repository.Path);
            var messages = Enumerable.Range(0, 20).Select(number => new string((char)('a' + number), 5000)).ToList();

            await Task.WhenAll(messages.Select(message => SaveAsync(client, id, new CommitDraft(message, null))));

            messages.ShouldContain((await GetAsync(client, id)).Message.ShouldNotBeNull());
            Directory.GetFiles(DraftDirectory).ShouldHaveSingleItem();
        });
    }

    [Theory]
    [InlineData("Second", null)]
    [InlineData("Third", "Third")]
    public async Task A_commit_removes_its_message_but_not_one_written_since(string saved, string? left)
    {
        _repository.Git("config", "user.name", "Alice Example");
        _repository.Git("config", "user.email", "alice@example.com");
        await RunSessionAsync(async client =>
        {
            var id = await OpenAsync(client, _repository.Path);
            _repository.WriteFile("a.txt", "b\n").Git("add", "a.txt");
            await SaveAsync(client, id, new CommitDraft(saved, null));
            var branch = _repository.Git("branch", "--show-current").Trim();

            using var refused = await client.PostAsJsonAsync($"/api/repos/{id}/commit", new CommitRequest("another", saved, null, null, null), Json, Ct);
            refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await GetAsync(client, id)).Message.ShouldBe(saved);

            using var response = await client.PostAsJsonAsync($"/api/repos/{id}/commit", new CommitRequest(branch, "Second", null, null, null), Json, Ct);

            response.StatusCode.ShouldBe(HttpStatusCode.OK);
            (await GetAsync(client, id)).Message.ShouldBe(left);
        });
    }

    [Fact]
    public async Task A_damaged_file_counts_as_no_message_and_is_kept()
    {
        await RunSessionAsync(async client =>
        {
            var id = await OpenAsync(client, _repository.Path);
            await SaveAsync(client, id, new CommitDraft("Draft", null));
            var file = Directory.GetFiles(DraftDirectory).ShouldHaveSingleItem();
            await File.WriteAllTextAsync(file, "{ \"Mess", Ct);

            (await GetAsync(client, id)).ShouldBe(CommitDraft.None);

            (await File.ReadAllTextAsync(file + ".damaged", Ct)).ShouldBe("{ \"Mess");
        });
    }

    [Fact]
    public async Task A_message_that_is_too_long_or_an_amendment_without_a_commit_is_refused()
    {
        await RunSessionAsync(async client =>
        {
            var uri = $"/api/repos/{await OpenAsync(client, _repository.Path)}/commit-draft";
            using var tooLong = await client.PutAsJsonAsync(uri, new CommitDraft(new string('a', CommitDraft.MaxMessageLength + 1), null), Json, Ct);
            using var unnamed = await client.PutAsJsonAsync(uri, new CommitDraft(null, new CommitAmendment(string.Empty, Fills: false, null)), Json, Ct);

            tooLong.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            unnamed.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        });
    }

    [Fact]
    public async Task Only_the_user_can_read_the_messages()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The profile of the user is private on Windows.");
        await RunSessionAsync(async client => await SaveAsync(client, await OpenAsync(client, _repository.Path), new CommitDraft("Draft", null)));

        if (!OperatingSystem.IsWindows())
        {
            File.GetUnixFileMode(DraftDirectory).ShouldBe(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public async Task A_message_that_did_not_change_for_long_is_removed()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await RunSessionAsync(
            async client =>
            {
                var id = await OpenAsync(client, _repository.Path);
                await SaveAsync(client, id, new CommitDraft("Draft", null));

                time.Advance(CommitDraftStore.Retention - TimeSpan.FromHours(1));
                _store!.Prune();
                (await GetAsync(client, id)).Message.ShouldBe("Draft");

                time.Advance(TimeSpan.FromHours(2));
                _store.Prune();
                (await GetAsync(client, id)).ShouldBe(CommitDraft.None);
            },
            time);
    }

    private async Task RunSessionAsync(Func<HttpClient, Task> session, TimeProvider? time = null)
    {
        await using var host = await TestBurlHost.StartAsync(
            new Dictionary<string, string?> { [AppPaths.StateDirectoryKey] = _stateDirectory },
            deleteStateDirectory: false,
            services: services => _ = time is null ? services : services.AddSingleton(time));
        _store = host.Services.GetRequiredService<CommitDraftStore>();
        using var client = host.CreateAuthenticatedClient();
        await session(client);
    }

    private static async Task<string> OpenAsync(HttpClient client, string path)
    {
        using var response = await client.PostAsJsonAsync("/api/repos/open", new OpenRepositoryRequest(path), Ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<RepositoryInfo>(Json, Ct))!.Id;
    }

    private static async Task<CommitDraft> GetAsync(HttpClient client, string repoId) =>
        (await client.GetFromJsonAsync<CommitDraft>($"/api/repos/{repoId}/commit-draft", Json, Ct))!;

    private static async Task SaveAsync(HttpClient client, string repoId, CommitDraft draft)
    {
        using var response = await client.PutAsJsonAsync($"/api/repos/{repoId}/commit-draft", draft, Json, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }
}
