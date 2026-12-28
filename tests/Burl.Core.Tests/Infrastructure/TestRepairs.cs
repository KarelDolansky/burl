using Burl.Core.Repair;
using Burl.Core.Writing;
using Burl.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Burl.Core.Tests.Infrastructure;

/// <summary>The repairs of a test, with their copies in a directory of its own.</summary>
internal sealed class TestRepairs : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("burl-repairs-");
    private readonly IOptions<RepairOptions> _options;

    public TestRepairs()
    {
        _options = Options.Create(new RepairOptions { Directory = _directory.FullName });
        Store = CreateStore(TimeProvider.System);
        Service = Create(Writers.CreateTrusting());
        Head = new HeadRepair(Store);
    }

    public RepairStore Store { get; }

    public RepairService Service { get; }

    public HeadRepair Head { get; }

    /// <summary>The number of the repairs that keep copies.</summary>
    public int Count => _directory.EnumerateDirectories().Count();

    public RepairStore CreateStore(TimeProvider time) => new(_options, time, NullLogger<RepairStore>.Instance);

    public RepairService Create(RepositoryWriter writer) => new(writer, Store, _options);

    /// <summary>The contents of all copies.</summary>
    public IReadOnlyList<byte[]> Copies() =>
        [.. _directory.EnumerateFiles("*", SearchOption.AllDirectories).Where(file => file.Name != "manifest.json").Select(file => File.ReadAllBytes(file.FullName))];

    public void Dispose() => TestDirectory.Delete(_directory.FullName);
}
