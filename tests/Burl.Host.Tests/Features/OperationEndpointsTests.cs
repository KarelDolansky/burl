using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Burl.Core.Operations;
using Burl.Core.Repositories;
using Burl.Core.Staging;
using Burl.Host.Features.Repositories;
using Burl.Host.Tests.Infrastructure;
using Burl.Testing;

namespace Burl.Host.Tests.Features;

public sealed class OperationEndpointsTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private readonly TestRepository _repository = TestRepository.Create();
    private TestBurlHost _host = null!;
    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _repository.WriteFile("a.txt", "a\n");
        _repository.Commit("Base");
        _repository.Git("config", "user.name", "Alice Example");
        _repository.Git("config", "user.email", "alice@example.com");
        _repository.Git("switch", "--quiet", "--create", "topic");
        _repository.WriteFile("a.txt", "topic\n");
        _repository.Commit("Topic");
        _repository.Git("switch", "--quiet", "main");
        _repository.WriteFile("a.txt", "main\n");
        _repository.Commit("Main");
        _host = await TestBurlHost.StartAsync();
        _client = _host.CreateAuthenticatedClient();
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _host.DisposeAsync();
        _repository.Dispose();
    }

    [Fact]
    public async Task A_merge_meant_for_a_branch_that_is_not_checked_out_any_more_is_refused()
    {
        var id = await OpenAsync();

        using var refused = await _client.PostAsJsonAsync($"/api/repos/{id}/merge", new StartOperationRequest("left", "refs/heads/topic"), Ct);

        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var problem = await refused.Content.ReadFromJsonAsync<JsonElement>(Ct);
        problem.GetProperty("type").GetString().ShouldEndWith("/branch-changed");
        problem.GetProperty("detail").GetString().ShouldNotBeNull().ShouldContain("'left'");
    }

    [Fact]
    public async Task A_conflicted_merge_is_resolved_with_one_side_and_committed()
    {
        var id = await OpenAsync();

        var outcome = await PostAsync<OperationOutcome>($"/api/repos/{id}/merge", new StartOperationRequest("main", "refs/heads/topic"));
        outcome.StoppedIn.ShouldBe(OperationInProgress.Merge);

        var details = await _client.GetFromJsonAsync<OperationDetails>($"/api/repos/{id}/operation", Json, Ct);
        details!.Operation.ShouldBe(OperationInProgress.Merge);
        details.Message.ShouldNotBeNull().ShouldStartWith("Merge branch 'topic'");
        var markers = await PostAsync<ConflictMarkersResponse>($"/api/repos/{id}/conflicts/markers", new ConflictMarkersRequest(["a.txt"]));
        markers.Paths.ShouldBe(["a.txt"]);

        var taken = await PostAsync<DiscardResult>($"/api/repos/{id}/conflicts/take", new TakeSideRequest(["a.txt"], ConflictSide.Incoming, null));
        taken.Paths.ShouldBe(["a.txt"]);
        (await _client.GetFromJsonAsync<IReadOnlyList<UndoableDiscard>>($"/api/repos/{id}/discard", Json, Ct))!
            .ShouldHaveSingleItem().ShouldSatisfyAllConditions(kept => kept.BackupId.ShouldBe(taken.BackupId), kept => kept.Cause.ShouldBe(DiscardCause.TakeSide));

        using (var stage = await _client.PostAsJsonAsync($"/api/repos/{id}/stage", new PathsRequest(["a.txt"]), Ct))
        {
            stage.StatusCode.ShouldBe(HttpStatusCode.NoContent, await stage.Content.ReadAsStringAsync(Ct));
        }

        using (var unseen = await _client.PostAsJsonAsync($"/api/repos/{id}/commit", new CommitRequest("main", details.Message, null, null, null), Ct))
        {
            unseen.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await unseen.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("type").GetString().ShouldEndWith("/operation-moved-on");
        }

        var seen = new CommitRequest("main", details.Message, null, details.Operation, details.Incoming);
        using (var commit = await _client.PostAsJsonAsync($"/api/repos/{id}/commit", seen, Json, Ct))
        {
            commit.StatusCode.ShouldBe(HttpStatusCode.OK, await commit.Content.ReadAsStringAsync(Ct));
        }

        _repository.Git("rev-parse", "HEAD^2").ShouldBe(_repository.Git("rev-parse", "topic"));
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("topic\n");
        (await _client.GetFromJsonAsync<OperationDetails>($"/api/repos/{id}/operation", Json, Ct))!.Operation.ShouldBeNull();
    }

    [Fact]
    public async Task A_rebase_reports_unresolved_conflicts_and_is_aborted()
    {
        _repository.Git("switch", "--quiet", "topic");
        var topic = _repository.Git("rev-parse", "HEAD");
        var id = await OpenAsync();

        (await PostAsync<OperationOutcome>($"/api/repos/{id}/rebase", new StartOperationRequest("topic", "refs/heads/main"))).StoppedIn.ShouldBe(OperationInProgress.Rebase);

        using (var unresolved = await _client.PostAsJsonAsync($"/api/repos/{id}/operation/continue", new OperationStepRequest(OperationInProgress.Rebase, topic), Json, Ct))
        {
            unresolved.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            var problem = await unresolved.Content.ReadFromJsonAsync<JsonElement>(Ct);
            problem.GetProperty("type").GetString().ShouldEndWith("/conflicts-unresolved");
            problem.GetProperty("paths")[0].GetString().ShouldBe("a.txt");
        }

        using (var other = await _client.PostAsJsonAsync($"/api/repos/{id}/operation/abort", new AbortOperationRequest(OperationInProgress.Merge, topic, null), Json, Ct))
        {
            other.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await other.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("type").GetString().ShouldEndWith("/operation-moved-on");
        }

        var request = new AbortOperationRequest(OperationInProgress.Rebase, topic, null);
        using (var abort = await _client.PostAsJsonAsync($"/api/repos/{id}/operation/abort", request, Json, Ct))
        {
            abort.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        _repository.Git("rev-parse", "HEAD").ShouldBe(topic);
        using var none = await _client.PostAsJsonAsync($"/api/repos/{id}/operation/abort", request, Json, Ct);
        none.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await none.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("type").GetString().ShouldEndWith("/no-operation");
    }

    [Fact]
    public async Task The_history_is_read_and_edited_and_pushed_commits_need_a_confirmation()
    {
        var main = _repository.Git("rev-parse", "HEAD");
        _repository.WriteFile("b.txt", "b\n");
        var head = _repository.Commit("Second");
        _repository.Git("update-ref", "refs/remotes/origin/main", main);
        var id = await OpenAsync();

        var history = await _client.GetFromJsonAsync<EditableHistory>($"/api/repos/{id}/history-edit?from={main}", Json, Ct);
        history!.Head.ShouldBe(head);
        history.Commits.Select(commit => commit.Message).ShouldBe(["Second", "Main"]);
        using (var other = await _client.GetAsync($"/api/repos/{id}/history-edit?from={_repository.Git("rev-parse", "topic")}", Ct))
        {
            other.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await other.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("type").GetString().ShouldEndWith("/history-not-editable");
        }

        var edit = new EditHistoryRequest("main", head, [new(main, HistoryEditAction.Keep, "Both"), new(head, HistoryEditAction.Squash, null)], null);
        using (var published = await _client.PostAsJsonAsync($"/api/repos/{id}/history-edit", edit, Json, Ct))
        {
            published.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await published.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("remoteBranch").GetString().ShouldBe("origin/main");
        }

        (await PostAsync<OperationOutcome>($"/api/repos/{id}/history-edit", edit with { EvenIfPublished = true })).StoppedIn.ShouldBeNull();
        _repository.Git("log", "--format=%s").Split('\n').ShouldBe(["Both", "Base"]);
        using var moved = await _client.PostAsJsonAsync($"/api/repos/{id}/history-edit", edit, Json, Ct);
        moved.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task A_cherry_pick_stops_at_a_conflict_and_a_revert_with_nothing_to_do_is_a_conflict()
    {
        var topic = _repository.Git("rev-parse", "topic");
        var id = await OpenAsync();

        (await PostAsync<OperationOutcome>($"/api/repos/{id}/cherry-pick", new StartOperationRequest("main", topic))).StoppedIn.ShouldBe(OperationInProgress.CherryPick);
        (await _client.GetFromJsonAsync<OperationDetails>($"/api/repos/{id}/operation", Json, Ct))!.Incoming.ShouldBe(topic);
        using (var abort = await _client.PostAsJsonAsync($"/api/repos/{id}/operation/abort", new AbortOperationRequest(OperationInProgress.CherryPick, topic, null), Json, Ct))
        {
            abort.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        (await PostAsync<OperationOutcome>($"/api/repos/{id}/revert", new StartOperationRequest("main", _repository.Git("rev-parse", "HEAD")))).StoppedIn.ShouldBeNull();
        using var nothing = await _client.PostAsJsonAsync($"/api/repos/{id}/revert", new StartOperationRequest("main", _repository.Git("rev-parse", "HEAD~1")), Ct);
        nothing.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await nothing.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("type").GetString().ShouldEndWith("/nothing-to-apply");
    }

    private async Task<T> PostAsync<T>(string url, object body)
    {
        using var response = await _client.PostAsJsonAsync(url, body, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<T>(Json, Ct))!;
    }

    private async Task<string> OpenAsync()
    {
        using var response = await _client.PostAsJsonAsync("/api/repos/open", new OpenRepositoryRequest(_repository.Path), Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<RepositoryInfo>(Ct))!.Id;
    }
}
