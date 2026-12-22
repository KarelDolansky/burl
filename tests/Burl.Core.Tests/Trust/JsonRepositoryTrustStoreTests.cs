using Burl.Core.Storage;
using Burl.Core.Trust;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Burl.Core.Tests.Trust;

public sealed class JsonRepositoryTrustStoreTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("burl-trust-");
    private readonly IDamagedFiles _damagedFiles = Substitute.For<IDamagedFiles>();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string TrustFile => Path.Combine(_directory.FullName, "trust.json");

    private string Repository => Path.Combine(_directory.FullName, "repository");

    public void Dispose() => _directory.Delete(recursive: true);

    private JsonRepositoryTrustStore CreateStore() => new(Options.Create(new TrustStoreOptions { FilePath = TrustFile }), _damagedFiles);

    [Fact]
    public async Task ADamagedFileTrustsNothingAndTakesNewDecisions()
    {
        using (var store = CreateStore())
        {
            await store.TrustAsync(Repository, Token);
        }

        var content = await File.ReadAllTextAsync(TrustFile, Token);
        await File.WriteAllTextAsync(TrustFile, content[..^3], Token);

        using (var damaged = CreateStore())
        {
            (await damaged.IsTrustedAsync(Repository, Token)).ShouldBeFalse();
            _damagedFiles.Received(1).Report(Arg.Is<DamagedFile>(file => file.Path == TrustFile && file.KeptAs != null));
            await damaged.TrustAsync(Repository, Token);
        }

        using var restarted = CreateStore();
        (await restarted.IsTrustedAsync(Repository, Token)).ShouldBeTrue();
    }
}
