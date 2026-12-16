namespace Burl.Core.Git;

/// <summary>Completed git invocation. Standard output is kept as bytes: parsers decode it (paths are raw bytes).</summary>
public sealed record GitResult(int ExitCode, ReadOnlyMemory<byte> StandardOutput, string StandardError);
