using Burl.Core.Storage;

namespace Burl.Benchmarks.Targets;

internal sealed class ConsoleDamagedFiles : IDamagedFiles
{
    public void Report(DamagedFile file) => Console.Error.WriteLine($"{file.Path} is damaged: {file.Reason}");
}
