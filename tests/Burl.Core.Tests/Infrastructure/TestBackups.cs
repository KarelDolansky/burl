using Burl.Core.Staging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Burl.Core.Tests.Infrastructure;

/// <summary>A store of copies in its own directory, deleted with the test.</summary>
internal sealed class TestBackups : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("burl-discarded-");

    public TestBackups(long maxBytes = 1024 * 1024) => Store = Create(maxBytes);

    public DiscardBackupStore Store { get; }

    /// <summary>Whether no copy is left, also none that cannot be restored.</summary>
    public bool IsEmpty => !_directory.EnumerateDirectories().Any();

    /// <summary>Another store in the same directory.</summary>
    public DiscardBackupStore Create(long maxBytes = 1024 * 1024, TimeProvider? time = null) =>
        new(Options.Create(new DiscardBackupOptions { Directory = _directory.FullName, MaxBytes = maxBytes }), time ?? TimeProvider.System, NullLogger<DiscardBackupStore>.Instance);

    public void Dispose() => _directory.Delete(recursive: true);
}
