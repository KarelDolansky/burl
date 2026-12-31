using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Burl.Core.Content;
using Burl.Core.Diff;
using Burl.Core.Models;
using Burl.Core.Repositories;
using Burl.Host.Features.Repositories;
using Burl.Host.Hosting;
using Burl.Host.Tests.Infrastructure;
using Burl.Testing;

namespace Burl.Host.Tests.Features;

public sealed class RepositoryEndpointsTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly TestRepository _repository = TestRepository.Create();
    private TestBurlHost _host = null!;
    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _repository.WriteFile("src/a.txt", "one\ntwo\nthree\n");
        _repository.Commit("Initial");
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
    public async Task Repository_endpoints_require_the_session_token()
    {
        using var anonymous = _host.CreateClient();

        using var response = await anonymous.PostAsJsonAsync("/api/repos/open", new OpenRepositoryRequest(_repository.Path), Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Repository_endpoints_reject_a_foreign_host_header()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/repos/open")
        {
            Content = JsonContent.Create(new OpenRepositoryRequest(_repository.Path)),
        };
        request.Headers.Host = "attacker.example:" + TestBurlHost.Port;

        using var response = await _client.SendAsync(request, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Open_returns_an_id_that_serves_status_file_and_hunks()
    {
        var repository = await OpenAsync(_repository.Path);
        _repository.WriteFile("src/a.txt", "one\n2\nthree\n");

        var status = await GetAsync<RepositoryStatus>($"/api/repos/{repository.Id}/status");
        var file = await GetAsync<FileContent>($"/api/repos/{repository.Id}/file?rev=HEAD&path=src/a.txt");
        var hunks = await GetAsync<FileHunks>($"/api/repos/{repository.Id}/diff/hunks?from=index&to=worktree&path=src/a.txt&whitespace=IgnoreAll");

        repository.IsBare.ShouldBeFalse();
        repository.Trust.IsRestricted.ShouldBeFalse();
        status.Branch.Head.ShouldBe("main");
        status.Changes.Unstaged.ShouldBe(1);
        status.Entries.ShouldHaveSingleItem().Path.ShouldBe("src/a.txt");
        file.Kind.ShouldBe(ContentKind.Text);
        file.Text.ShouldBe("one\ntwo\nthree\n");
        hunks.Hunks.ShouldHaveSingleItem().ShouldBe(new Hunk(2, 1, 2, 1));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(200, false)]
    [InlineData(200, true)]
    public async Task Damaged_index_is_reported_with_commands_that_repair_it(int zeros, bool isSparse)
    {
        _repository.WriteFile("other/b.txt", "b\n");
        _repository.Commit("Other");
        if (isSparse)
        {
            _repository.Git("sparse-checkout", "set", "--cone", "src");
        }

        _repository.WriteFile("src/a.txt", "one\n2\nthree\n");
        var repository = await OpenAsync(_repository.Path);
        await File.WriteAllBytesAsync(Path.Combine(_repository.GitDirectory, "index"), new byte[zeros], Ct);

        using var response = await _client.GetAsync($"/api/repos/{repository.Id}/status", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var problem = await ReadProblemAsync(response);
        problem.GetProperty("type").GetString().ShouldBe(ProblemTypes.Base + "index-damaged");
        var detail = problem.GetProperty("detail").GetString().ShouldNotBeNull();
        foreach (var command in Regex.Matches(detail, "'git (?<arguments>[^']+)'").Select(match => match.Groups["arguments"].Value).Take(isSparse ? 2 : 1))
        {
            _repository.Git(command.Split(' '));
        }

        var status = await GetAsync<RepositoryStatus>($"/api/repos/{repository.Id}/status");
        status.Entries.Select(entry => entry.Path).ShouldBe(["src/a.txt"]);
    }

    [Fact]
    public async Task Files_and_untracked_list_paths()
    {
        _repository.WriteFile("new/b.txt", "b\n").WriteFile("new/deep/c.txt", "c\n");
        var repository = await OpenAsync(_repository.Path);

        var status = await GetAsync<RepositoryStatus>($"/api/repos/{repository.Id}/status");
        var files = await GetAsync<string[]>($"/api/repos/{repository.Id}/files");
        var untracked = await GetAsync<string[]>($"/api/repos/{repository.Id}/untracked?dir=new/");

        status.Entries.ShouldHaveSingleItem().Path.ShouldBe("new/");
        files.ShouldBe(["src/a.txt"]);
        untracked.ShouldBe(["new/b.txt", "new/deep/c.txt"]);
    }

    [Fact]
    public async Task Untracked_rejects_directories_outside_the_working_tree()
    {
        var repository = await OpenAsync(_repository.Path);

        using var response = await _client.GetAsync($"/api/repos/{repository.Id}/untracked?dir=..", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("src/../../outside.txt")]
    [InlineData(".git/config")]
    [InlineData("/etc/passwd")]
    public async Task File_rejects_paths_outside_the_working_tree(string path)
    {
        var repository = await OpenAsync(_repository.Path);

        foreach (var rev in new[] { "worktree", "index", "HEAD" })
        {
            using var response = await _client.GetAsync($"/api/repos/{repository.Id}/file?rev={rev}&path={Uri.EscapeDataString(path)}", Ct);

            response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, $"{rev}:{path}");
            (await ReadProblemAsync(response)).GetProperty("type").GetString().ShouldEndWith("/invalid-path");
        }
    }

    [Fact]
    public async Task Hunks_reject_paths_outside_the_working_tree()
    {
        var repository = await OpenAsync(_repository.Path);

        using var response = await _client.GetAsync($"/api/repos/{repository.Id}/diff/hunks?from=HEAD&to=worktree&path=src/a.txt&oldPath=../a.txt", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData("file?rev=HEAD&path=")]
    [InlineData("file?rev=worktree&path=")]
    [InlineData("diff/hunks?from=HEAD&to=worktree&path=")]
    [InlineData("tree?rev=HEAD&path=")]
    [InlineData("blame?rev=HEAD&path=")]
    [InlineData("file-history?rev=HEAD&path=")]
    [InlineData("line-history?rev=HEAD&start=1&end=1&path=")]
    [InlineData("untracked?dir=")]
    [InlineData("log?path=")]
    public async Task Reads_reject_paths_inside_the_git_directory(string endpoint)
    {
        var repository = await OpenAsync(_repository.Path);

        using var response = await _client.GetAsync($"/api/repos/{repository.Id}/{endpoint}.git/config", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync(Ct));
        (await response.Content.ReadAsStringAsync(Ct)).ShouldContain("invalid-path");
    }

    [Theory]
    [InlineData("utf-7")]
    [InlineData("no-such-encoding")]
    public async Task File_rejects_an_unsupported_encoding(string encoding)
    {
        var repository = await OpenAsync(_repository.Path);

        using var response = await _client.GetAsync($"/api/repos/{repository.Id}/file?rev=HEAD&path=src/a.txt&encoding={encoding}", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync(Ct)).ShouldContain("not a supported encoding");
    }

    [Fact]
    public async Task Lists_of_paths_are_not_limited_by_the_length_of_a_url()
    {
        _repository.WriteFile("src/a.txt", "changed\n");
        var repository = await OpenAsync(_repository.Path);
        List<string> paths = [.. Enumerable.Range(0, 1000).Select(number => $"some/long/directory/name/file-{number:D4}.txt"), "src/a.txt"];

        using var response = await _client.PostAsJsonAsync($"/api/repos/{repository.Id}/diff/files", new ChangedFilesRequest("HEAD", "worktree", paths), Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        (await response.Content.ReadAsStringAsync(Ct)).ShouldContain("src/a.txt");
    }

    [Fact]
    public async Task Revision_that_looks_like_an_option_is_rejected()
    {
        var repository = await OpenAsync(_repository.Path);

        using var response = await _client.GetAsync($"/api/repos/{repository.Id}/file?rev=--output=x&path=src/a.txt", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Unknown_repository_id_is_404()
    {
        using var response = await _client.GetAsync("/api/repos/0000000000000000/status", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await ReadProblemAsync(response)).GetProperty("type").GetString().ShouldEndWith("/repository-not-open");
    }

    [Fact]
    public async Task Opening_a_directory_outside_any_repository_is_404()
    {
        var directory = Directory.CreateTempSubdirectory("burl-not-a-repo-");
        try
        {
            using var response = await _client.PostAsJsonAsync("/api/repos/open", new OpenRepositoryRequest(directory.FullName), Ct);

            response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await ReadProblemAsync(response)).GetProperty("type").GetString().ShouldEndWith("/not-a-repository");
        }
        finally
        {
            directory.Delete();
        }
    }

    [Fact]
    public async Task Unknown_revision_reports_the_git_error()
    {
        var repository = await OpenAsync(_repository.Path);

        using var response = await _client.GetAsync($"/api/repos/{repository.Id}/diff/hunks?from=no-such-branch&to=worktree&path=src/a.txt", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        var problem = await ReadProblemAsync(response);
        problem.GetProperty("type").GetString().ShouldEndWith("/git-command-failed");
        problem.GetProperty("standardError").GetString()!.ShouldContain("no-such-branch");
    }

    [Fact]
    public async Task Trust_flow_restricts_then_trusts_and_revokes()
    {
        _repository.Git("config", "core.fsmonitor", "hook-command");

        var opened = await OpenAsync(_repository.Path);
        opened.Trust.IsRestricted.ShouldBeTrue();
        opened.Trust.CommandSettings.ShouldHaveSingleItem().Key.ShouldBe("core.fsmonitor");

        using var trust = await _client.PutAsync($"/api/repos/{opened.Id}/trust", null, Ct);
        var trusted = await trust.Content.ReadFromJsonAsync<TrustInfo>(Json, Ct);
        trusted!.IsTrusted.ShouldBeTrue();
        trusted.IsRestricted.ShouldBeFalse();
        (await GetAsync<TrustInfo>($"/api/repos/{opened.Id}/trust")).IsTrusted.ShouldBeTrue();
        (await OpenAsync(_repository.Path)).Id.ShouldBe(opened.Id);

        using var revoke = await _client.DeleteAsync($"/api/repos/{opened.Id}/trust", Ct);
        var revoked = await revoke.Content.ReadFromJsonAsync<TrustInfo>(Json, Ct);
        revoked!.IsRestricted.ShouldBeTrue();
    }

    [Fact]
    public async Task Trust_is_remembered_across_sessions()
    {
        _repository.Git("config", "core.fsmonitor", "hook-command");
        var configDirectory = Directory.CreateTempSubdirectory("burl-config-").FullName;
        var configuration = new Dictionary<string, string?> { [AppPaths.ConfigDirectoryKey] = configDirectory };
        try
        {
            await using (var first = await TestBurlHost.StartAsync(configuration))
            {
                using var client = first.CreateAuthenticatedClient();
                using var opened = await client.PostAsJsonAsync("/api/repos/open", new OpenRepositoryRequest(_repository.Path), Ct);
                var repository = await opened.Content.ReadFromJsonAsync<RepositoryInfo>(Json, Ct);
                using var trust = await client.PutAsync($"/api/repos/{repository!.Id}/trust", null, Ct);
                trust.StatusCode.ShouldBe(HttpStatusCode.OK);
            }

            await using var second = await TestBurlHost.StartAsync(configuration);
            using var secondClient = second.CreateAuthenticatedClient();
            using var reopened = await secondClient.PostAsJsonAsync("/api/repos/open", new OpenRepositoryRequest(_repository.Path), Ct);
            (await reopened.Content.ReadFromJsonAsync<RepositoryInfo>(Json, Ct))!.Trust.IsTrusted.ShouldBeTrue();
        }
        finally
        {
            Directory.Delete(configDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task Read_endpoints_never_write_the_index()
    {
        _repository.WriteFile("src/a.txt", "one\n2\nthree\n").WriteFile("new/b.txt", "b\n");
        File.SetLastWriteTimeUtc(_repository.FullPath("src/a.txt"), DateTime.UtcNow.AddHours(-1));
        var indexPath = Path.Combine(_repository.GitDirectory, "index");
        var content = await File.ReadAllBytesAsync(indexPath, Ct);
        var lastWrite = File.GetLastWriteTimeUtc(indexPath);

        var repository = await OpenAsync(_repository.Path);
        string[] urls =
        [
            $"/api/repos/{repository.Id}/status",
            $"/api/repos/{repository.Id}/files",
            $"/api/repos/{repository.Id}/untracked?dir=new/",
            $"/api/repos/{repository.Id}/trust",
            $"/api/repos/{repository.Id}/file?rev=worktree&path=src/a.txt",
            $"/api/repos/{repository.Id}/file?rev=index&path=src/a.txt",
            $"/api/repos/{repository.Id}/file?rev=HEAD&path=src/a.txt",
            $"/api/repos/{repository.Id}/diff/hunks?from=index&to=worktree&path=src/a.txt",
            $"/api/repos/{repository.Id}/diff/hunks?from=HEAD&to=index&path=src/a.txt",
            $"/api/repos/{repository.Id}/diff/hunks?from=HEAD&to=worktree&path=src/a.txt",
            $"/api/repos/{repository.Id}/refs",
            $"/api/repos/{repository.Id}/log?path=src/a.txt",
        ];
        foreach (var url in urls)
        {
            using var response = await _client.GetAsync(url, Ct);
            response.StatusCode.ShouldBe(HttpStatusCode.OK, url);
        }

        (await File.ReadAllBytesAsync(indexPath, Ct)).ShouldBe(content);
        File.GetLastWriteTimeUtc(indexPath).ShouldBe(lastWrite);
        File.Exists(indexPath + ".lock").ShouldBeFalse();
    }

    [Fact]
    public async Task Close_forgets_the_repository()
    {
        var repository = await OpenAsync(_repository.Path);
        var listed = await GetAsync<RepositoryInfo[]>("/api/repos");

        using var close = await _client.DeleteAsync($"/api/repos/{repository.Id}", Ct);
        using var status = await _client.GetAsync($"/api/repos/{repository.Id}/status", Ct);

        listed.ShouldHaveSingleItem().Id.ShouldBe(repository.Id);
        close.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        status.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await GetAsync<RepositoryInfo[]>("/api/repos")).ShouldBeEmpty();
    }

    [Fact]
    public async Task Order_puts_the_repositories_in_the_order_of_the_tabs()
    {
        using var other = TestRepository.Create();
        var first = await OpenAsync(_repository.Path);
        var second = await OpenAsync(other.Path);

        using var ordered = await _client.PutAsJsonAsync("/api/repos/order", new OrderRepositoriesRequest([second.Id, "closed", first.Id]), Ct);

        ordered.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await GetAsync<RepositoryInfo[]>("/api/repos")).Select(repository => repository.Id).ShouldBe([second.Id, first.Id]);
        using var close = await _client.DeleteAsync($"/api/repos/{second.Id}", Ct);
    }

    private async Task<RepositoryInfo> OpenAsync(string path)
    {
        using var response = await _client.PostAsJsonAsync("/api/repos/open", new OpenRepositoryRequest(path), Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<RepositoryInfo>(Json, Ct))!;
    }

    private async Task<T> GetAsync<T>(string url)
    {
        using var response = await _client.GetAsync(url, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<T>(Json, Ct))!;
    }

    private static async Task<JsonElement> ReadProblemAsync(HttpResponseMessage response)
    {
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }
}
