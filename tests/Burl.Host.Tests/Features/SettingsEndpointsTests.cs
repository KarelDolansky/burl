using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Burl.Core.Diff;
using Burl.Core.Files;
using Burl.Host.Features.Repositories;
using Burl.Host.Features.Settings;
using Burl.Host.Hosting;
using Burl.Host.Tests.Infrastructure;
using Burl.Testing;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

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
        var preferences = Preferences.Default with { Theme = ThemePreference.Dark, DarkTheme = DarkTheme.Slate };
        using var put = await _client.PutAsJsonAsync("/api/settings/preferences", preferences, Json, Ct);
        put.StatusCode.ShouldBe(HttpStatusCode.OK);

        await using var restarted = await TestBurlHost.StartAsync(Configuration);
        using var client = restarted.CreateAuthenticatedClient();
        (await GetSettingsAsync(client)).Preferences.ShouldBe(preferences);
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
            AnnotateAuthor = false,
            AnnotateCommit = true,
            CodeFont = "'Fira Code', monospace",
            CodeFontSize = 15,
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

    [Theory]
    [InlineData(Preferences.MinCodeFontSize - 1)]
    [InlineData(Preferences.MaxCodeFontSize + 1)]
    public async Task Code_font_sizes_out_of_range_are_rejected(double size)
    {
        using var put = await _client.PutAsJsonAsync("/api/settings/preferences", Preferences.Default with { CodeFontSize = size }, Json, Ct);

        put.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await GetSettingsAsync(_client)).Preferences.ShouldBe(Preferences.Default);
    }

    [Fact]
    public async Task An_overlong_code_font_is_rejected()
    {
        var font = new string('a', Preferences.MaxCodeFontLength + 1);

        using var put = await _client.PutAsJsonAsync("/api/settings/preferences", Preferences.Default with { CodeFont = font }, Json, Ct);

        put.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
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
    public async Task Values_that_do_not_fit_leave_the_other_settings_as_they_are()
    {
        await File.WriteAllTextAsync(
            Path.Combine(_configDirectory, "settings.json"),
            """
            {
              "Preferences": { "Theme": "Dark", "DarkTheme": "Unknown", "ContextLines": 1000, "Density": 1, "WordWrap": true },
              "RecentRepositories": ["ssh://server.test/one", null, 5],
              "SavedRepositories": ["ssh://server.test/two"]
            }
            """,
            Ct);
        await using var restarted = await TestBurlHost.StartAsync(Configuration);
        using var client = restarted.CreateAuthenticatedClient();

        var settings = await GetSettingsAsync(client);

        settings.Preferences.ShouldBe(Preferences.Default with { Theme = ThemePreference.Dark, WordWrap = true });
        settings.RecentRepositories.Select(repository => repository.Path).ShouldBe(["ssh://server.test/one"]);
        settings.SavedRepositories.Select(repository => repository.Path).ShouldBe(["ssh://server.test/two"]);
        using var put = await client.PutAsJsonAsync("/api/settings/preferences", settings.Preferences with { WordWrap = false }, Json, Ct);
        put.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_repository_opens_when_the_settings_cannot_be_saved()
    {
        Directory.CreateDirectory(Path.Combine(_configDirectory, "settings.json"));
        using var repository = TestRepository.Create();

        using var open = await _client.PostAsJsonAsync("/api/repos/open", new OpenRepositoryRequest(repository.Path), Ct);

        open.StatusCode.ShouldBe(HttpStatusCode.OK, await open.Content.ReadAsStringAsync(Ct));
        using var put = await _client.PutAsJsonAsync("/api/settings/preferences", Preferences.Default, Json, Ct);
        put.IsSuccessStatusCode.ShouldBeFalse();
    }

    [Fact]
    public async Task Keyboard_shortcut_overrides_are_saved_and_survive_a_restart()
    {
        (await GetSettingsAsync(_client)).KeyboardShortcuts.Overrides.ShouldBeEmpty();
        var shortcuts = new KeyboardShortcuts(new Dictionary<string, IReadOnlyList<string>>
        {
            ["tab.next"] = ["Ctrl+Tab", "Ctrl+Alt+Right"],
            ["tab.close"] = [],
            ["view.history"] = ["Ctrl+Shift+F12", "Alt+,"],
        });

        using var put = await _client.PutAsJsonAsync("/api/settings/keyboard-shortcuts", shortcuts, Json, Ct);

        put.StatusCode.ShouldBe(HttpStatusCode.OK);
        await using var restarted = await TestBurlHost.StartAsync(Configuration);
        using var client = restarted.CreateAuthenticatedClient();
        var overrides = (await GetSettingsAsync(client)).KeyboardShortcuts.Overrides;
        overrides.Keys.ShouldBe(["tab.next", "tab.close", "view.history"], ignoreOrder: true);
        overrides["tab.next"].ShouldBe(["Ctrl+Tab", "Ctrl+Alt+Right"]);
        overrides["tab.close"].ShouldBeEmpty();
        overrides["view.history"].ShouldBe(["Ctrl+Shift+F12", "Alt+,"]);
    }

    [Theory]
    [InlineData("""{ "overrides": { "Tab.Next": ["Ctrl+Tab"] } }""")]
    [InlineData("""{ "overrides": { "next": ["Ctrl+Tab"] } }""")]
    [InlineData("""{ "overrides": { "tab.next": ["Tab+Ctrl"] } }""")]
    [InlineData("""{ "overrides": { "tab.next": ["Ctrl+tab"] } }""")]
    [InlineData("""{ "overrides": { "tab.next": ["Ctrl+Shift"] } }""")]
    [InlineData("""{ "overrides": { "tab.next": ["Ctrl+Tab", "Ctrl+Tab"] } }""")]
    [InlineData("""{ "overrides": { "tab.next": ["F1", "F2", "F3", "F4", "F5"] } }""")]
    [InlineData("""{ "overrides": { "tab.next": [null] } }""")]
    [InlineData("""{ "overrides": { "tab.next": null } }""")]
    [InlineData("""{ "overrides": null }""")]
    public async Task Invalid_keyboard_shortcuts_are_rejected(string body)
    {
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");

        using var put = await _client.PutAsync("/api/settings/keyboard-shortcuts", content, Ct);

        put.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await GetSettingsAsync(_client)).KeyboardShortcuts.Overrides.ShouldBeEmpty();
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
    public async Task Repositories_on_a_drive_that_does_not_answer_are_not_marked_as_missing()
    {
        var probe = Substitute.For<IPathProbe>();
        probe.LookAsync(Arg.Any<string>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>()).ThrowsAsync(new DriveNotRespondingException());
        await using var host = await TestBurlHost.StartAsync(services: services => services.AddSingleton(probe));
        using var client = host.CreateAuthenticatedClient();
        var path = Path.Combine(Path.GetTempPath(), "on-a-drive");

        using var response = await client.PutAsJsonAsync("/api/settings/saved", new SaveRepositoryRequest(path), Ct);

        (await response.Content.ReadFromJsonAsync<SettingsResponse>(Json, Ct))!.SavedRepositories.ShouldHaveSingleItem().Exists.ShouldBeTrue();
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

    [Fact]
    public async Task Saved_repositories_keep_their_order_and_canonical_locations_and_can_be_removed()
    {
        using var local = TestRepository.Create();

        await SaveAsync("alice@server.test:/srv/app");
        await SaveAsync(local.Path);
        var saved = await SaveAsync("ssh://alice@server.test/srv/app");

        saved.Select(repository => repository.Path).ShouldBe(["ssh://alice@server.test/srv/app", local.Path]);
        saved[0].Name.ShouldBe("app on server.test");
        saved[0].Exists.ShouldBeTrue();
        using var delete = await _client.DeleteAsync($"/api/settings/saved?location={Uri.EscapeDataString("server.test:/srv/app")}", Ct);
        (await delete.Content.ReadFromJsonAsync<SettingsResponse>(Json, Ct))!.SavedRepositories.Count.ShouldBe(2);
        using var deleteSaved = await _client.DeleteAsync($"/api/settings/saved?location={Uri.EscapeDataString("alice@server.test:/srv/app")}", Ct);
        (await deleteSaved.Content.ReadFromJsonAsync<SettingsResponse>(Json, Ct))!.SavedRepositories.ShouldHaveSingleItem().Path.ShouldBe(local.Path);
    }

    [Theory]
    [InlineData("relative/repo")]
    [InlineData("-oProxyCommand=x:/srv/app")]
    [InlineData("")]
    public async Task Saving_an_invalid_location_is_refused(string location)
    {
        using var response = await _client.PutAsJsonAsync("/api/settings/saved", new SaveRepositoryRequest(location), Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await GetSettingsAsync(_client)).SavedRepositories.ShouldBeEmpty();
    }

    private async Task<IReadOnlyList<RecentRepository>> SaveAsync(string location)
    {
        using var response = await _client.PutAsJsonAsync("/api/settings/saved", new SaveRepositoryRequest(location), Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<SettingsResponse>(Json, Ct))!.SavedRepositories;
    }

    private static async Task<SettingsResponse> GetSettingsAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<SettingsResponse>("/api/settings", Json, Ct))!;
}
