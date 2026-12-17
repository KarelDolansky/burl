using System.Text.RegularExpressions;
using Burl.Core.Parsing;

namespace Burl.Core.History;

/// <summary>Matches a <see cref="TextFilter"/> against a commit's message, id, author name and author e-mail.</summary>
public sealed class CommitTextMatcher
{
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(250);

    private readonly Func<string, bool> _matches;

    private CommitTextMatcher(Func<string, bool> matches) => _matches = matches;

    /// <exception cref="ArgumentException">The text is empty, or not a valid regular expression.</exception>
    public static CommitTextMatcher Create(TextFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        if (filter.Text.Length == 0)
        {
            throw new ArgumentException("The search text is empty.", nameof(filter));
        }

        if (!filter.Regex)
        {
            var comparison = filter.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            return new CommitTextMatcher(value => value.Contains(filter.Text, comparison));
        }

        Regex regex;
        try
        {
            regex = new Regex(
                filter.Text,
                RegexOptions.CultureInvariant | (filter.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase),
                MatchTimeout);
        }
        catch (ArgumentException ex)
        {
            throw new ArgumentException($"The search text is not a valid regular expression: {ex.Message}", nameof(filter), ex);
        }

        return new CommitTextMatcher(value =>
        {
            try
            {
                return regex.IsMatch(value);
            }
            catch (RegexMatchTimeoutException ex)
            {
                throw new ArgumentException("The regular expression takes too long to match. Simplify it.", nameof(filter), ex);
            }
        });
    }

    public bool Matches(CommitWithMessage commit)
    {
        ArgumentNullException.ThrowIfNull(commit);
        var summary = commit.Summary;
        return _matches(commit.Message) || _matches(summary.Id) || _matches(summary.AuthorName) || _matches(summary.AuthorEmail);
    }
}
