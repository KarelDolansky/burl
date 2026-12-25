using System.Collections.Concurrent;

namespace Burl.Core.Tests.Infrastructure;

/// <summary>Keeps the progress lines a command reported.</summary>
internal sealed class ProgressLines : IProgress<string>
{
    private readonly ConcurrentQueue<string> _lines = new();

    public IReadOnlyCollection<string> Lines => _lines;

    public void Report(string value) => _lines.Enqueue(value);
}
