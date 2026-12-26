using System.Text;
using Burl.Core.Git;
using Burl.Core.Operations;
using Burl.Core.Parsing;

namespace Burl.Core.Writing;

/// <summary>
/// Keeps hold of the local changes while git merges. When git gives up a merge, for example because it cannot write a
/// file, it resets all tracked files to HEAD and then applies the changes again, those of files outside the merge too. It
/// does not say when that fails, and the changes are in no file and in no list then.
/// </summary>
internal sealed class MergeRollback
{
    private const int Done = 0;
    private const int Conflicts = 1;
    private readonly WriteSession _session;
    private readonly string _changes;

    private MergeRollback(WriteSession session, string changes)
    {
        _session = session;
        _changes = changes;
    }

    /// <summary>Notes the local changes right before the merge.</summary>
    /// <returns><see langword="null"/> when there are none.</returns>
    /// <exception cref="GitCommandFailedException">git cannot stash the changes, so it could not bring them back either.</exception>
    /// <exception cref="BinaryAsTextException">git would bring back some of them with other bytes.</exception>
    public static async Task<MergeRollback?> PrepareAsync(WriteSession session, CancellationToken cancellationToken)
    {
        var result = await session.RunAsync(["stash", "create"], cancellationToken);
        await BinaryAsText.EnsureNoneAsync(session, BinaryAsText.Reported(result.StandardError), commit: null, cancellationToken);
        var changes = Encoding.ASCII.GetString(result.StandardOutput.Span).Trim();
        return changes.Length == 0 ? null : new MergeRollback(session, changes);
    }

    /// <summary>Adds the changes to the list of stashes when the merge has lost some of them. Call it when git has ended.</summary>
    /// <param name="exitCode">The exit code of the merge; null when git did not end by itself.</param>
    /// <returns><see langword="null"/> when all of the changes are where they were.</returns>
    public async Task<ChangesPutAside?> KeepAsync(int? exitCode)
    {
        if (exitCode is Done or Conflicts
            || await OperationHead.IsMergingAsync(_session.Repository, CancellationToken.None))
        {
            return null;
        }

        return await AreLostAsync(_changes, []) || await AreLostAsync(_changes + "^2", ["--cached"])
            ? await AutoStash.AddToListAsync(_session, _changes)
            : null;
    }

    /// <param name="changed">A commit with the changes as they were.</param>
    /// <param name="where">Where they are now: the options that make <c>git diff</c> compare with it.</param>
    private async Task<bool> AreLostAsync(string changed, string[] where)
    {
        try
        {
            var own = await PathsAsync([_changes + "^1", changed]);
            return own.Count > 0 && own.Overlaps(await PathsAsync([.. where, changed]));
        }
        catch (Exception exception) when (exception is GitCommandFailedException or GitTimeoutException)
        {
            return true;
        }
    }

    /// <summary>The files with other content; <c>--name-only</c> also lists those with only another time of the last change.</summary>
    private async Task<HashSet<string>> PathsAsync(string[] compared)
    {
        var result = await _session.ReadAsync(["diff", "--numstat", "--no-renames", "-z", .. compared, "--"], CancellationToken.None);
        var fields = Encoding.UTF8.GetString(result.StandardOutput.Span).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var paths = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < fields.Length;)
        {
            paths.Add(NumstatParser.ReadEntry(fields, ref i).Path);
        }

        return paths;
    }
}
