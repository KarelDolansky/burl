namespace Burl.Host.Cli;

/// <summary><c>burl blame</c> as typed, before git validates it.</summary>
/// <param name="Target">
/// <c>&lt;file&gt;</c> or <c>&lt;file&gt;:&lt;line&gt;</c>, the file relative to the current directory; told apart by the
/// files of HEAD.
/// </param>
public sealed record BlameCommand(string Target);
