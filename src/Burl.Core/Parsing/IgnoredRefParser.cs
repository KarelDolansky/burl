using Burl.Core.Refs;

namespace Burl.Core.Parsing;

/// <summary>Reads the warnings of <c>git for-each-ref</c> about refs it left out. git has no other output for them.</summary>
public static class IgnoredRefParser
{
    private static readonly (string Text, UnreadableRefReason Reason)[] Warnings =
    [
        ("warning: ignoring broken ref ", UnreadableRefReason.Damaged),
        ("warning: ignoring ref with broken name ", UnreadableRefReason.InvalidName),
    ];

    /// <summary>The refs named, each once, in their order. Other lines are skipped.</summary>
    public static IReadOnlyList<UnreadableRef> Parse(string standardError)
    {
        ArgumentNullException.ThrowIfNull(standardError);
        var ignored = new List<UnreadableRef>();
        foreach (var line in standardError.Split('\n').Select(line => line.TrimEnd('\r')))
        {
            foreach (var (text, reason) in Warnings)
            {
                if (line.StartsWith(text, StringComparison.Ordinal))
                {
                    ignored.Add(new UnreadableRef(line[text.Length..], reason));
                }
            }
        }

        return [.. ignored.Distinct()];
    }
}
