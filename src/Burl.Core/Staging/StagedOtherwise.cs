using System.Text.RegularExpressions;
using Burl.Core.Git;
using Burl.Core.Writing;

namespace Burl.Core.Staging;

/// <summary>What git stages in another form than it has in the working tree. It only warns of that and ends with success.</summary>
internal static partial class StagedOtherwise
{
    /// <param name="session">The write.</param>
    /// <param name="standardError">What <c>git add</c> wrote.</param>
    /// <param name="colliding">What was left out because it has several names.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="StagedOtherwiseException">There is something.</exception>
    public static async Task EnsureNoneAsync(
        WriteSession session, string standardError, CollidingPaths colliding, CancellationToken cancellationToken)
    {
        var converted = await BinaryAsText.FindAsync(session, BinaryAsText.Reported(standardError), cancellationToken);
        var links = new List<string>();
        foreach (var path in Repository().Matches(standardError).Select(warning => warning.Groups["path"].Value))
        {
            if (!await IsSubmoduleAsync(session, path, cancellationToken))
            {
                links.Add(path);
            }
        }

        if (converted.Count > 0 || links.Count > 0 || colliding.Paths.Count > 0)
        {
            throw new StagedOtherwiseException(converted, links, colliding);
        }
    }

    /// <summary>git warns also of a repository that <c>.gitmodules</c> has already.</summary>
    private static async Task<bool> IsSubmoduleAsync(WriteSession session, string path, CancellationToken cancellationToken)
    {
        try
        {
            await session.ReadAsync(["submodule", "status", "--", path], cancellationToken);
            return true;
        }
        catch (GitCommandFailedException)
        {
            return false;
        }
    }

    /// <summary>Stable in the C locale.</summary>
    [GeneratedRegex(@"^warning: adding embedded git repository: (?<path>.+?)\r?$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex Repository();
}

/// <summary>Some of what was to be staged is not in the index as it is in the working tree; the rest is.</summary>
/// <param name="converted">Binary files that <c>.gitattributes</c> calls text: the index has other bytes.</param>
/// <param name="links">Repositories inside of this one: the index has only the id of their commit.</param>
/// <param name="colliding">Files that have several names in the index; they are not staged.</param>
public sealed class StagedOtherwiseException(IReadOnlyList<string> converted, IReadOnlyList<string> links, CollidingPaths colliding)
    : Exception(string.Join(' ', ((string?[])[OfConverted(converted), OfLinks(links), OfColliding(colliding)]).OfType<string>()))
{
    public IReadOnlyList<string> Converted => converted;

    public IReadOnlyList<string> Links => links;

    public IReadOnlyList<string> Colliding => colliding.Paths;

    private static string? OfConverted(IReadOnlyList<string> paths) => paths.Count == 0
        ? null
        : $"git does not store the bytes that {FilesInTheWayException.Name(paths)} {(paths.Count == 1 ? "has" : "have")} in the folder. {BinaryAsTextException.Cause(paths)} Before you commit, add {BinaryAsTextException.Line(paths)} at the end of .gitattributes, unstage {(paths.Count == 1 ? "the file and stage it" : "the files and stage them")} again.";

    private static string? OfLinks(IReadOnlyList<string> paths) => paths.Count == 0
        ? null
        : $"Of {FilesInTheWayException.Name(paths)} git stores only the id of the last commit and no files, because {(paths.Count == 1 ? "it is a repository of its own" : "they are repositories of their own")}: a clone of this repository does not have them. To store the files here, unstage {(paths.Count == 1 ? "it and move its .git folder" : "them and move their .git folders")} away. To make a submodule of it, unstage it and run 'git submodule add <address> {paths[0]}'.";

    private static string? OfColliding(CollidingPaths files) => files.Paths.Count == 0
        ? null
        : $"{FilesInTheWayException.Name(files.Paths)} {(files.Paths.Count == 1 ? "is" : "are")} not staged. This disk does not tell upper and lower case apart, so {FilesInTheWayException.Name(files.Names)} are one file here, and git would store the content of one as that of the other. If the repository needs only one of them, run 'git rm --cached' with the other name and commit.";
}
