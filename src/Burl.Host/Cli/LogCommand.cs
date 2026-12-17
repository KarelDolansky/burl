namespace Burl.Host.Cli;

/// <summary><c>burl log</c> as typed, before git validates it.</summary>
/// <param name="Arguments">Revisions, exclusions, ranges and paths before <c>--</c>, told apart like git does.</param>
/// <param name="Paths">Paths after <c>--</c>, relative to the current directory.</param>
/// <param name="Lines"><c>-L</c>: the history of a range of lines instead of commits; <see langword="null"/> for none.</param>
public sealed record LogCommand(IReadOnlyList<string> Arguments, IReadOnlyList<string> Paths, LineRangeArgument? Lines = null);
