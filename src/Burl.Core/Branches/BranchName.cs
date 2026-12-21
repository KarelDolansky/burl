using System.Buffers;

namespace Burl.Core.Branches;

/// <summary>The rules of <c>git check-ref-format --branch</c> for a new local branch name.</summary>
public static class BranchName
{
    private static readonly SearchValues<char> Forbidden = SearchValues.Create(" ~^:?*[\\");

    /// <returns>The name, unchanged.</returns>
    /// <exception cref="ArgumentException">git would not accept the name for a branch.</exception>
    public static string Validate(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var problem = Problem(name);
        return problem is null ? name : throw new ArgumentException($"'{name}' is not a valid branch name: {problem}", nameof(name));
    }

    private static string? Problem(string name)
    {
        if (name.Length == 0)
        {
            return "it is empty.";
        }

        if (name[0] == '-')
        {
            return "it starts with '-'.";
        }

        if (name == "@" || name.Contains("@{", StringComparison.Ordinal))
        {
            return "it is '@' or contains '@{'.";
        }

        if (name.Contains("..", StringComparison.Ordinal))
        {
            return "it contains '..'.";
        }

        if (name.Any(character => character < 0x20 || character == 0x7f) || name.AsSpan().ContainsAny(Forbidden))
        {
            return "it contains a space, a control character or one of ~ ^ : ? * [ \\.";
        }

        if (name[^1] == '/' || name[^1] == '.' || name[0] == '/')
        {
            return "it starts or ends with '/', or ends with '.'.";
        }

        foreach (var component in name.Split('/'))
        {
            if (component.Length == 0)
            {
                return "it contains '//'.";
            }

            if (component[0] == '.' || component.EndsWith(".lock", StringComparison.Ordinal))
            {
                return "a part starts with '.' or ends with '.lock'.";
            }
        }

        return name == "HEAD" ? "HEAD is not a branch name." : null;
    }
}
