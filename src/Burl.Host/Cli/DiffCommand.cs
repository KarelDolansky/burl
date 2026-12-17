namespace Burl.Host.Cli;

/// <summary><c>burl diff</c> as typed, before git validates it.</summary>
/// <param name="Staged"><c>--staged</c> or <c>--cached</c>.</param>
/// <param name="Arguments">Revisions and paths before <c>--</c>, told apart like git does.</param>
/// <param name="Paths">Paths after <c>--</c>, relative to the current directory.</param>
public sealed record DiffCommand(bool Staged, IReadOnlyList<string> Arguments, IReadOnlyList<string> Paths);
