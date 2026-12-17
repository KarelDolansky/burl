namespace Burl.Host.Cli;

/// <summary><c>burl show</c> as typed, before git validates it.</summary>
/// <param name="Revision">The commit to show; <see langword="null"/> for HEAD.</param>
public sealed record ShowCommand(string? Revision);
