using System.Net;
using System.Net.Http.Json;
using Burl.Core.Storage;
using Burl.Host.Features.Repositories;
using Burl.Host.Hosting;
using Burl.Host.Tests.Infrastructure;
using Burl.Testing;

namespace Burl.Host.Tests.Features;

public sealed class DamagedFilesEndpointsTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("burl-damaged-");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _directory.Delete(recursive: true);

    [Fact]
    public async Task Damaged_files_do_not_block_repositories_and_are_listed_until_dismissed()
    {
        using var repository = TestRepository.Create();
        repository.Git("config", "filter.example.clean", "example");
        var config = Directory.CreateDirectory(Path.Combine(_directory.FullName, "config")).FullName;
        string[] files = [Path.Combine(config, "settings.json"), Path.Combine(config, "trusted-repositories.json")];
        foreach (var file in files)
        {
            await File.WriteAllTextAsync(file, "{ damaged", Ct);
        }

        await using var host = await TestBurlHost.StartAsync(
            new Dictionary<string, string?> { [AppPaths.StateDirectoryKey] = _directory.FullName, [AppPaths.ConfigDirectoryKey] = config },
            deleteStateDirectory: false);
        using var client = host.CreateAuthenticatedClient();

        using var open = await client.PostAsJsonAsync("/api/repos/open", new OpenRepositoryRequest(repository.Path), Ct);
        open.StatusCode.ShouldBe(HttpStatusCode.OK, await open.Content.ReadAsStringAsync(Ct));

        var damaged = (await client.GetFromJsonAsync<List<DamagedFile>>("/api/app/damaged-files", Ct)).ShouldNotBeNull();
        damaged.Select(file => file.Path).ShouldBe(files, ignoreOrder: true);
        damaged.ShouldAllBe(file => File.Exists(file.KeptAs));

        using var dismiss = await client.DeleteAsync("/api/app/damaged-files", Ct);
        dismiss.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await client.GetFromJsonAsync<List<DamagedFile>>("/api/app/damaged-files", Ct)).ShouldBeEmpty();
    }
}
