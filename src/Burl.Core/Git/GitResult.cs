using System.Text;

namespace Burl.Core.Git;

/// <summary>Completed git invocation. Standard output is kept as bytes: parsers decode it (paths are raw bytes).</summary>
public sealed record GitResult(int ExitCode, ReadOnlyMemory<byte> StandardOutput, string StandardError)
{
    /// <summary>What git and the hooks it ran said to the user, without progress lines that were replaced by the next one.</summary>
    internal string Messages()
    {
        var lines = (Encoding.UTF8.GetString(StandardOutput.Span).Trim() + "\n" + StandardError.Trim())
            .Split('\n')
            .Select(line => line.TrimEnd('\r'))
            .Select(line => line[(line.LastIndexOf('\r') + 1)..]);
        return string.Join('\n', lines).Trim();
    }
}
