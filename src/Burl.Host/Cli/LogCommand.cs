namespace Burl.Host.Cli;

/// <summary><c>burl log</c> as typed, before git validates it.</summary>
/// <param name="Arguments">Revisions, exclusions, ranges and paths before <c>--</c>, told apart like git does.</param>
/// <param name="Paths">Paths after <c>--</c>, relative to the current directory.</param>
public sealed record LogCommand(IReadOnlyList<string> Arguments, IReadOnlyList<string> Paths);
