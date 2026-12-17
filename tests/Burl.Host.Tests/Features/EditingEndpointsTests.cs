using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Burl.Core.Content;
using Burl.Core.Diff;
using Burl.Host.Features.Repositories;
using Burl.Host.Tests.Infrastructure;
using Burl.Testing;

namespace Burl.Host.Tests.Features;

public sealed class EditingEndpointsTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly TestRepository _repository = TestRepository.Create();
    private TestBurlHost _host = null!;
    private HttpClient _client = null!;
    private string _id = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _repository.WriteFile("src/a.txt", "one\r\ntwo\r\nthree\r\n");
        _repository.Commit("Initial");
        _host = await TestBurlHost.StartAsync();
        _client = _host.CreateAuthenticatedClient();
        using var response = await _client.PostAsJsonAsync("/api/repos/open", new OpenRepositoryRequest(_repository.Path), Ct);
        _id = (await response.Content.ReadFromJsonAsync<RepositoryInfo>(Json, Ct))!.Id;
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _host.DisposeAsync();
        _repository.Dispose();
    }

    [Fact]
    public async Task An_editing_session_saves_the_file_and_leaves_git_untouched()
    {
        var before = GitDirectorySnapshot();

        var file = await GetAsync<FileContent>($"/api/repos/{_id}/file?rev=worktree&path=src/a.txt");
        var hunks = await PostAsync<FileHunks>(
            $"/api/repos/{_id}/diff/hunks-for-buffer",
            new BufferHunksRequest("index", "src/a.txt", null, "one\n2\nthree\nfour\n", WhitespaceMode.None, null));
        var merged = await PostAsync<FileHunks>(
            $"/api/repos/{_id}/diff/hunks-for-texts",
            new TextHunksRequest("one\ntwo\n", "one\nthree\n", null));
        var saved = await PutAsync<FileSaveResult>(
            $"/api/repos/{_id}/file?path=src/a.txt",
            new FileSaveRequest("one\n2\nthree\nfour\n", file.Encoding!, file.HasByteOrderMark, file.ContentHash!));
        var reread = await GetAsync<FileContent>($"/api/repos/{_id}/file?rev=worktree&path=src/a.txt");

        file.ContentHash.ShouldBe(ContentHash.Of("one\r\ntwo\r\nthree\r\n"u8));
        hunks.Hunks.ShouldBe([new Hunk(2, 1, 2, 1), new Hunk(3, 0, 4, 1)]);
        merged.Hunks.ShouldBe([new Hunk(2, 1, 2, 1)]);
        (await File.ReadAllTextAsync(_repository.FullPath("src/a.txt"), Ct)).ShouldBe("one\r\n2\r\nthree\r\nfour\r\n");
        saved.ContentHash.ShouldBe(reread.ContentHash);
        GitDirectorySnapshot().ShouldBe(before);
    }

    [Fact]
    public async Task Saving_over_an_external_change_is_a_conflict()
    {
        var file = await GetAsync<FileContent>($"/api/repos/{_id}/file?rev=worktree&path=src/a.txt");
        _repository.WriteFile("src/a.txt", "theirs\n");

        using var response = await _client.PutAsJsonAsync(
            $"/api/repos/{_id}/file?path=src/a.txt",
            new FileSaveRequest("mine\n", "utf-8", false, file.ContentHash!),
            Json,
            Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        problem.GetProperty("type").GetString().ShouldEndWith("/file-changed-on-disk");
        problem.GetProperty("currentHash").GetString().ShouldBe(ContentHash.Of("theirs\n"u8));
        (await File.ReadAllTextAsync(_repository.FullPath("src/a.txt"), Ct)).ShouldBe("theirs\n");
    }

    [Fact]
    public async Task Characters_the_encoding_cannot_hold_are_listed()
    {
        var file = await GetAsync<FileContent>($"/api/repos/{_id}/file?rev=worktree&path=src/a.txt&encoding=windows-1250");

        using var response = await _client.PutAsJsonAsync(
            $"/api/repos/{_id}/file?path=src/a.txt",
            new FileSaveRequest("日本\n", "windows-1250", false, file.ContentHash!),
            Json,
            Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        problem.GetProperty("type").GetString().ShouldEndWith("/unrepresentable-characters");
        problem.GetProperty("characters").EnumerateArray().Select(c => c.GetString()).ShouldBe(["日", "本"]);
    }

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData(".git/config")]
    [InlineData(".GIT/HEAD")]
    [InlineData("src")]
    public async Task Saving_outside_the_working_tree_or_to_a_directory_is_refused(string path)
    {
        var before = GitDirectorySnapshot();

        using var response = await _client.PutAsJsonAsync(
            $"/api/repos/{_id}/file?path={Uri.EscapeDataString(path)}",
            new FileSaveRequest("x", "utf-8", false, ""),
            Json,
            Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        GitDirectorySnapshot().ShouldBe(before);
    }

    private Dictionary<string, string> GitDirectorySnapshot() =>
        Directory.EnumerateFiles(_repository.GitDirectory, "*", SearchOption.AllDirectories)
            .ToDictionary(file => Path.GetRelativePath(_repository.GitDirectory, file), file => ContentHash.Of(File.ReadAllBytes(file)));

    private async Task<T> GetAsync<T>(string url)
    {
        using var response = await _client.GetAsync(url, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<T>(Json, Ct))!;
    }

    private async Task<T> PostAsync<T>(string url, object body)
    {
        using var response = await _client.PostAsJsonAsync(url, body, Json, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<T>(Json, Ct))!;
    }

    private async Task<T> PutAsync<T>(string url, object body)
    {
        using var response = await _client.PutAsJsonAsync(url, body, Json, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<T>(Json, Ct))!;
    }
}
