using System.Text;

namespace Burl.Core.Parsing;

/// <summary>One variable from <c>git config --list --show-scope --show-origin -z</c>.</summary>
/// <param name="Scope"><c>system</c>, <c>global</c>, <c>local</c>, <c>worktree</c> or <c>command</c>.</param>
/// <param name="Origin">Where it is defined, for example <c>file:.git/config</c> or <c>command line:</c>.</param>
/// <param name="Key">Canonical key: section and variable lower case, subsection as written.</param>
/// <param name="Value">Value; <see langword="null"/> for a key written without <c>=</c> (boolean true).</param>
public sealed record ConfigEntry(string Scope, string Origin, string Key, string? Value)
{
    /// <summary>Defined by the repository itself (its config, worktree config and files they include).</summary>
    public bool IsRepositoryLocal => Scope is "local" or "worktree";
}

/// <summary>Parses <c>git config --list --show-scope --show-origin -z</c>: <c>scope NUL origin NUL key [LF value] NUL</c>.</summary>
public static class ConfigListParser
{
    /// <exception cref="GitOutputException">The output does not have that shape.</exception>
    public static IReadOnlyList<ConfigEntry> Parse(ReadOnlySpan<byte> output)
    {
        var fields = new List<string>();
        while (!output.IsEmpty)
        {
            var end = output.IndexOf((byte)0);
            if (end < 0)
            {
                throw new GitOutputException("git config output does not end with a NUL terminator; was -z passed?");
            }

            fields.Add(Encoding.UTF8.GetString(output[..end]));
            output = output[(end + 1)..];
        }

        if (fields.Count % 3 != 0)
        {
            throw new GitOutputException("git config output is not made of scope, origin and variable triples; were --show-scope and --show-origin passed?");
        }

        var entries = new List<ConfigEntry>(fields.Count / 3);
        for (var i = 0; i < fields.Count; i += 3)
        {
            var variable = fields[i + 2];
            var newline = variable.IndexOf('\n', StringComparison.Ordinal);
            entries.Add(newline < 0
                ? new ConfigEntry(fields[i], fields[i + 1], variable, null)
                : new ConfigEntry(fields[i], fields[i + 1], variable[..newline], variable[(newline + 1)..]));
        }

        return entries;
    }
}
