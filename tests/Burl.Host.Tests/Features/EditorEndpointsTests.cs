using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Burl.Core.Processes;
using Burl.Host.Editor;
using Burl.Host.Features.Editor;
using Burl.Host.Features.Repositories;
using Burl.Host.Features.Settings;
using Burl.Host.Tests.Editor;
using Burl.Host.Tests.Infrastructure;
using Burl.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Burl.Host.Tests.Features;

public sealed class EditorEndpointsTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly EditorTestFiles _files = new();
    private readonly RecordingStarter _starter = new();
    private readonly TestRepository _repository = TestRepository.Create();
    private TestBurlHost _host = null!;
    private HttpClient _client = null!;
    private string _code = null!;
    private string _xdgOpen = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var bin = _files.CreateDirectory("bin");
        _code = TestProgram.Create(bin, "code");
        _xdgOpen = TestProgram.Create(bin, "xdg-open");
        var environment = EditorTestFiles.PathEnvironment(bin);
        _repository.WriteFile("src/app.ts", "one\ntwo\n");
        _repository.Commit("Initial");
        var git = new ExecutableLocator(new ProcessSystemEnvironment()).FindOnPath("git");
        _host = await TestBurlHost.StartAsync(new Dictionary<string, string?> { ["Burl:Git:ExecutablePath"] = git }, services: services =>
        {
            services.AddSingleton<ISystemEnvironment>(environment);
            services.AddSingleton<IProcessStarter>(_starter);
        });
        _client = _host.CreateAuthenticatedClient();
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _host.DisposeAsync();
        _repository.Dispose();
        _files.Dispose();
    }

    [Fact]
    public async Task The_detected_editor_and_the_installed_presets_are_listed()
    {
        var editor = await _client.GetFromJsonAsync<EditorInfo>("/api/editor", Json, Ct);

        editor!.Name.ShouldBe("Visual Studio Code");
        editor.Source.ShouldBe(EditorSource.Detected);
        editor.SupportsLine.ShouldBeTrue();
        editor.Problem.ShouldBeNull();
        editor.Presets.Single(preset => preset.Id == "vscode").Installed.ShouldBeTrue();
        editor.Presets.Single(preset => preset.Id == "zed").Installed.ShouldBeFalse();
    }

    [Fact]
    public async Task A_file_opens_at_the_requested_line()
    {
        var repoId = await OpenRepositoryAsync();

        using var response = await _client.PostAsJsonAsync($"/api/repos/{repoId}/open-in-editor", new OpenInEditorRequest("src/app.ts", 2), Json, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var started = _starter.Started.ShouldHaveSingleItem();
        started.FileName.ShouldBe(_code);
        started.ArgumentList.ShouldBe(["--goto", $"{_repository.FullPath("src/app.ts")}:2"]);
    }

    [Fact]
    public async Task The_editor_test_opens_a_sample_file_at_line_3()
    {
        using var response = await _client.PostAsync("/api/editor/test", null, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var started = _starter.Started.ShouldHaveSingleItem();
        started.FileName.ShouldBe(_code);
        started.ArgumentList[0].ShouldBe("--goto");
        var target = started.ArgumentList[1];
        target.ShouldEndWith("Burl editor test.txt:3");
        var file = target[..^2];
        File.ReadAllLines(file)[2].ShouldBe("The cursor should be on this line.");
        started.WorkingDirectory.ShouldBe(Path.GetDirectoryName(file));
    }

    [Theory]
    [InlineData("missing.txt", HttpStatusCode.NotFound, "file-not-found")]
    [InlineData("../outside.txt", HttpStatusCode.BadRequest, "invalid-path")]
    [InlineData(".git/config", HttpStatusCode.BadRequest, "invalid-path")]
    public async Task Only_existing_working_tree_files_open(string path, HttpStatusCode status, string problem)
    {
        var repoId = await OpenRepositoryAsync();

        using var response = await _client.PostAsJsonAsync($"/api/repos/{repoId}/open-in-editor", new OpenInEditorRequest(path, null), Json, Ct);

        response.StatusCode.ShouldBe(status);
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("type").GetString().ShouldEndWith("/" + problem);
        _starter.Started.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("src/app.ts", "src")]
    [InlineData("src", "")]
    public async Task The_folder_that_contains_a_file_or_directory_opens(string path, string folder)
    {
        var repoId = await OpenRepositoryAsync();

        using var response = await _client.PostAsJsonAsync($"/api/repos/{repoId}/open-folder", new OpenFolderRequest(path), Json, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var started = _starter.Started.ShouldHaveSingleItem();
        var expected = Path.TrimEndingDirectorySeparator(_repository.FullPath(folder));
        if (OperatingSystem.IsWindows())
        {
            started.FileName.ShouldBe(expected);
        }
        else
        {
            started.FileName.ShouldBe(_xdgOpen);
            started.ArgumentList.ShouldBe([expected]);
        }
    }

    [Theory]
    [InlineData("missing", HttpStatusCode.NotFound, "file-not-found")]
    [InlineData("../outside", HttpStatusCode.BadRequest, "invalid-path")]
    [InlineData(".git/hooks", HttpStatusCode.BadRequest, "invalid-path")]
    [InlineData("", HttpStatusCode.BadRequest, "invalid-path")]
    public async Task Only_folders_of_working_tree_entries_open(string path, HttpStatusCode status, string problem)
    {
        var repoId = await OpenRepositoryAsync();

        using var response = await _client.PostAsJsonAsync($"/api/repos/{repoId}/open-folder", new OpenFolderRequest(path), Json, Ct);

        response.StatusCode.ShouldBe(status);
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("type").GetString().ShouldEndWith("/" + problem);
        _starter.Started.ShouldBeEmpty();
    }

    [Fact]
    public async Task Editor_settings_are_validated_saved_and_used()
    {
        using var invalid = await _client.PutAsJsonAsync("/api/settings/editor", new EditorSettings(Command: "my-editor --line {line}"), Json, Ct);
        invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await invalid.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("type").GetString().ShouldEndWith("/invalid-editor-settings");

        using var valid = await _client.PutAsJsonAsync("/api/settings/editor", new EditorSettings(Preset: "zed"), Json, Ct);
        valid.StatusCode.ShouldBe(HttpStatusCode.OK);

        (await _client.GetFromJsonAsync<SettingsResponse>("/api/settings", Json, Ct))!.Editor.ShouldBe(new EditorSettings(Preset: "zed"));
        var editor = await _client.GetFromJsonAsync<EditorInfo>("/api/editor", Json, Ct);
        editor!.Source.ShouldBe(EditorSource.Setting);
        editor.Problem.ShouldBe("Zed was not found.");

        var repoId = await OpenRepositoryAsync();
        using var open = await _client.PostAsJsonAsync($"/api/repos/{repoId}/open-in-editor", new OpenInEditorRequest("src/app.ts", 1), Json, Ct);
        open.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await open.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("type").GetString().ShouldEndWith("/editor-unavailable");
    }

    private async Task<string> OpenRepositoryAsync()
    {
        using var response = await _client.PostAsJsonAsync("/api/repos/open", new OpenRepositoryRequest(_repository.Path), Ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<RepositoryInfo>(Json, Ct))!.Id;
    }
}
