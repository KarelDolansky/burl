using System.Text;
using Burl.Core.Files;
using Burl.Core.Git;
using Burl.Core.Parsing;
using Burl.Core.Repositories;

namespace Burl.Core.Content;

/// <summary>The entry of a path in a tree or in the index. Unlike <c>cat-file</c> before git 2.51, it tells a submodule from a path that does not exist.</summary>
/// <param name="IsSubmodule">The entry is the commit of a submodule.</param>
/// <param name="ObjectId">The blob, the tree or the commit.</param>
internal sealed record RecordedEntry(bool IsSubmodule, string ObjectId)
{
    private const string SubmoduleMode = "160000 ";

    private const string SubmoduleLine = "Subproject commit ";

    /// <summary>The entry on a side other than the working tree; null when the side or the path does not exist.</summary>
    public static async Task<RecordedEntry?> FindAsync(RepositoryContext repository, FileSide side, string path, CancellationToken cancellationToken) => side.Kind switch
    {
        FileSideKind.Revision => await InTreeAsync(repository, side.Revision!, path, cancellationToken),
        FileSideKind.Index => (await InIndexAsync(repository, path, cancellationToken)).GetValueOrDefault('0'),
        FileSideKind.ConflictBase => (await InIndexAsync(repository, path, cancellationToken)).GetValueOrDefault('1'),
        FileSideKind.ConflictHead => (await InIndexAsync(repository, path, cancellationToken)).GetValueOrDefault('2'),
        FileSideKind.ConflictIncoming => (await InIndexAsync(repository, path, cancellationToken)).GetValueOrDefault('3'),
        _ => throw new ArgumentException("The working tree has no recorded entries.", nameof(side)),
    };

    /// <summary>The commit that is checked out in a submodule; null when the path is no submodule or its directory is gone.</summary>
    public static async Task<string?> CheckedOutCommitAsync(RepositoryContext repository, string path, CancellationToken cancellationToken)
    {
        var stages = await InIndexAsync(repository, path, cancellationToken);
        var stage = "023".FirstOrDefault(candidate => stages.GetValueOrDefault(candidate) is { IsSubmodule: true });
        if (stage == default)
        {
            return null;
        }

        // Of a conflict git compares the working tree with one side only when it is told which.
        string[] side = stage == '0' ? [] : ["-" + stage];
        var diff = await repository.Runner.RunAsync(repository.Request(["diff", "-U0", "--no-color", "--no-renames", .. side, "--", path]), cancellationToken);
        var lines = Encoding.UTF8.GetString(diff.StandardOutput.Span).Split('\n');
        if (lines.FirstOrDefault(line => line.StartsWith("+" + SubmoduleLine, StringComparison.Ordinal)) is { } added)
        {
            return added[(1 + SubmoduleLine.Length)..];
        }

        return lines.Any(line => line.StartsWith("-" + SubmoduleLine, StringComparison.Ordinal)) ? null : stages[stage].ObjectId;
    }

    private static async Task<RecordedEntry?> InTreeAsync(RepositoryContext repository, string revision, string path, CancellationToken cancellationToken)
    {
        var entry = TreeParser.Parse(await ReadAsync(repository, ["ls-tree", "-z", "-l", revision, "--", path], cancellationToken))
            .FirstOrDefault(candidate => candidate.Path == path);
        return entry is null ? null : new RecordedEntry(entry.Kind == TreeEntryKind.Submodule, entry.ObjectId);
    }

    /// <summary>The entries of a path by stage, from <c>ls-files --stage -z</c>: <c>&lt;mode&gt; &lt;object&gt; &lt;stage&gt;\t&lt;path&gt;</c>.</summary>
    private static async Task<IReadOnlyDictionary<char, RecordedEntry>> InIndexAsync(RepositoryContext repository, string path, CancellationToken cancellationToken) =>
        Encoding.UTF8.GetString(await ReadAsync(repository, ["ls-files", "--stage", "-z", "--", path], cancellationToken))
            .Split('\0')
            .Where(entry => entry.EndsWith("\t" + path, StringComparison.Ordinal))
            .Select(entry => entry[..entry.IndexOf('\t', StringComparison.Ordinal)])
            .ToDictionary(entry => entry[^1], entry => new RecordedEntry(entry.StartsWith(SubmoduleMode, StringComparison.Ordinal), entry.Split(' ')[1]));

    /// <summary>The output, empty when the revision or the index does not exist.</summary>
    private static async Task<byte[]> ReadAsync(RepositoryContext repository, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var result = await repository.Runner.RunAsync(
            repository.Request(arguments) with { SuccessExitCodes = new HashSet<int> { 0, 128 } },
            cancellationToken);
        return result.StandardOutput.ToArray();
    }
}
