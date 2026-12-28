using Burl.Core.Repair;
using Burl.Core.Tests.Infrastructure;
using Microsoft.Extensions.Time.Testing;

namespace Burl.Core.Tests.Repair;

public sealed class RepairStoreTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("burl-repaired-");
    private readonly TestRepairs _repairs = new();

    public void Dispose()
    {
        _repairs.Dispose();
        _directory.Delete(recursive: true);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<RepairCopies> KeepAsync(RepairStore store)
    {
        var file = Path.Combine(_directory.FullName, "index");
        await File.WriteAllTextAsync(file, "damaged", Token);
        return await store.CreateAsync(_directory.FullName, [(DamagedFileKind.Index, file), (DamagedFileKind.Head, Path.Combine(_directory.FullName, "HEAD"))], Token);
    }

    [Fact]
    public async Task Read_GivesTheDamagedFiles()
    {
        var copies = await KeepAsync(_repairs.Store);

        var read = await _repairs.Store.ReadAsync(copies.Id, _directory.FullName, Token);

        (await _repairs.Store.ReadCopyAsync(read, read.Files[0], Token)).ShouldBe("damaged"u8.ToArray());
        (await _repairs.Store.ReadCopyAsync(read, read.Files[1], Token)).ShouldBeEmpty();
        await Should.ThrowAsync<RepairNotFoundException>(() => _repairs.Store.ReadAsync(copies.Id, _directory.FullName + "2", Token));
    }

    [Fact]
    public async Task Prune_RemovesOnlyWhatIsOlderThanTheRetention()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var store = _repairs.CreateStore(time);
        var copies = await KeepAsync(store);
        time.Advance(TimeSpan.FromDays(29));
        store.Prune();
        _repairs.Count.ShouldBe(1);

        time.Advance(TimeSpan.FromDays(2));
        store.Prune();

        _repairs.Count.ShouldBe(0);
        store.KeptUntil(copies).ShouldBe(copies.Created.AddDays(30));
    }
}
