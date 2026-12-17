using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Burl.Core.Diff;
using Burl.Host.Features.Repositories;
using Burl.Host.Features.Settings;
using Burl.Host.Hosting;
using Burl.Host.Tests.Infrastructure;
using Burl.Testing;

namespace Burl.Host.Tests.Features;

public sealed class SettingsEndpointsTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly string _configDirectory = Directory.CreateTempSubdirectory("burl-settings-").FullName;
    private TestBurlHost _host = null!;
    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dictionary<string, string?> Configuration => new() { [AppPaths.ConfigDirectoryKey] = _configDirectory };

    public async ValueTask InitializeAsync()
    {
        _host = await TestBurlHost.StartAsync(Configuration);
        _client = _host.CreateAuthenticatedClient();
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _host.DisposeAsync();
        Directory.Delete(_configDirectory, recursive: true);
    }

    [Fact]
    public async Task Without_a_settings_file_the_defaults_apply()
    {
        var settings = await GetSettingsAsync(_client);

        settings.Preferences.ShouldBe(Preferences.Default);
        settings.RecentRepositories.ShouldBeEmpty();
    }

    [Fact]
    public async Task Preferences_are_saved_and_survive_a_restart()
    {
        using var put = await _client.PutAsJsonAsync("/api/settings/preferences", Preferences.Default with { Theme = ThemePreference.Dark }, Json, Ct);
        put.StatusCode.ShouldBe(HttpStatusCode.OK);

        await using var restarted = await TestBurlHost.StartAsync(Configuration);
        using var client = restarted.CreateAuthenticatedClient();
        (await GetSettingsAsync(client)).Preferences.Theme.ShouldBe(ThemePreference.Dark);
    }

    [Fact]
    public async Task View_preferences_are_saved()
    {
        var preferences = Preferences.Default with
        {
            ChangeListLayout = ChangeListLayout.Tree,
            DiffLayout = DiffLayout.Unified,
            Highlight = IntralineHighlight.Characters,
            Whitespace = WhitespaceMode.IgnoreAll,
            CollapseUnchanged = false,
            ContextLines = 7,
            SyncScroll = false,
            WordWrap = true,
            SyntaxHighlighting = false,
        };

        using var put = await _client.PutAsJsonAsync("/api/settings/preferences", preferences, Json, Ct);

        put.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await GetSettingsAsync(_client)).Preferences.ShouldBe(preferences);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(Preferences.MaxContextLines + 1)]
    public async Task Context_lines_out_of_range_are_rejected(int contextLines)
    {
        using var put = await _client.PutAsJsonAsync("/api/settings/preferences", Preferences.Default with { ContextLines = contextLines }, Json, Ct);

        put.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await GetSettingsAsync(_client)).Preferences.ShouldBe(Preferences.Default);
    }

    [Fact]
    public async Task A_settings_file_without_newer_preferences_keeps_their_defaults()
    {
        await File.WriteAllTextAsync(Path.Combine(_configDirectory, "settings.json"), """{ "Preferences": { "Theme": "Dark" } }""", Ct);
        await using var restarted = await TestBurlHost.StartAsync(Configuration);
        using var client = restarted.CreateAuthenticatedClient();

        var preferences = (await GetSettingsAsync(client)).Preferences;

        preferences.ShouldBe(Preferences.Default with { Theme = ThemePreference.Dark });
    }

    [Fact]
    public async Task Opening_a_repository_puts_it_first_in_the_recent_list()
    {
        using var first = TestRepository.Create();
        using var second = TestRepository.Create();
        first.WriteFile("src/a.txt", "a\n");

        await OpenAsync(first.FullPath("src"));
        await OpenAsync(second.Path);
        await OpenAsync(first.Path);

        var recent = (await GetSettingsAsync(_client)).RecentRepositories;
        recent.Select(repository => repository.Path).ShouldBe([first.Path, second.Path]);
        recent[0].Name.ShouldBe(Path.GetFileName(first.Path));
        recent[0].Exists.ShouldBeTrue();
    }

    [Fact]
    public async Task Recent_repositories_can_be_removed_and_missing_ones_are_marked()
    {
        using var kept = TestRepository.Create();
        var removed = TestRepository.Create();
        await OpenAsync(removed.Path);
        await OpenAsync(kept.Path);
        var removedPath = removed.Path;
        removed.Dispose();

        var before = (await GetSettingsAsync(_client)).RecentRepositories;
        using var delete = await _client.DeleteAsync($"/api/settings/recent?path={Uri.EscapeDataString(kept.Path)}", Ct);
        var after = (await delete.Content.ReadFromJsonAsync<SettingsResponse>(Json, Ct))!.RecentRepositories;

        before.Single(repository => repository.Path == removedPath).Exists.ShouldBeFalse();
        after.ShouldHaveSingleItem().Path.ShouldBe(removedPath);
    }

    [Fact]
    public async Task The_recent_list_keeps_the_newest_entries()
    {
        var repositories = Enumerable.Range(0, SettingsStore.MaxRecentRepositories + 2).Select(_ => TestRepository.Create()).ToList();
        try
        {
            foreach (var repository in repositories)
            {
                await OpenAsync(repository.Path);
            }

            var recent = (await GetSettingsAsync(_client)).RecentRepositories;
            recent.Count.ShouldBe(SettingsStore.MaxRecentRepositories);
            recent[0].Path.ShouldBe(repositories[^1].Path);
        }
        finally
        {
            repositories.ForEach(repository => repository.Dispose());
        }
    }

    private async Task OpenAsync(string path)
    {
        using var response = await _client.PostAsJsonAsync("/api/repos/open", new OpenRepositoryRequest(path), Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
    }

    private static async Task<SettingsResponse> GetSettingsAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<SettingsResponse>("/api/settings", Json, Ct))!;
}
