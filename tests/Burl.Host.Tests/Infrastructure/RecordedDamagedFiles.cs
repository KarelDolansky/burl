using Burl.Core.Storage;

namespace Burl.Host.Tests.Infrastructure;

internal sealed class RecordedDamagedFiles : IDamagedFiles
{
    public List<DamagedFile> Files { get; } = [];

    public void Report(DamagedFile file) => Files.Add(file);
}
