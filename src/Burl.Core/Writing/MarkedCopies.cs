using System.Text;
using Burl.Core.Content;
using Burl.Core.Files;
using Burl.Core.Git;
using Burl.Core.Operations;
using Burl.Core.Storage;

namespace Burl.Core.Writing;

/// <summary>
/// Keeps files that <c>git update-index --assume-unchanged</c> hides while git merges. When git gives up a merge, for whatever
/// reason, it resets them too, and it does not know that they had changes. The copies are objects of the repository that
/// nothing names, so git deletes them when it cleans up.
/// </summary>
internal sealed class MarkedCopies
{
    private const int Done = 0;
    private const int Conflicts = 1;
    private readonly WriteSession _session;
    private readonly List<Copy> _copies = [];

    private MarkedCopies(WriteSession session) => _session = session;

    /// <summary>Copies the files right before the merge.</summary>
    /// <param name="session">The write.</param>
    /// <param name="files">Files with hidden changes.</param>
    /// <param name="cancellationToken">Cancels the copying.</param>
    /// <exception cref="MarkedFilesChangedException">Not all of them can be copied.</exception>
    public static async Task<MarkedCopies> MakeAsync(WriteSession session, IReadOnlyList<string> files, CancellationToken cancellationToken)
    {
        var copies = new MarkedCopies(session);
        foreach (var file in files)
        {
            var location = Path.Combine(session.Repository.WorkingTree!, file);
            if (FileType.Of(location) != FileKind.Regular)
            {
                throw new MarkedFilesChangedException([file]);
            }

            try
            {
                await using var content = SharedFileReader.TryOpen(location) ?? throw new FileNotFoundException(null, location);
                var stored = await session.RunAsync(["hash-object", "-w", "-t", "blob", "--stdin"], WriteInput.None with { StandardInput = content }, cancellationToken);
                copies._copies.Add(new Copy(
                    file,
                    Encoding.ASCII.GetString(stored.StandardOutput.Span).Trim(),
                    OperatingSystem.IsWindows() ? null : File.GetUnixFileMode(location)));
            }
            catch (Exception exception) when (exception is GitCommandFailedException or IOException or UnauthorizedAccessException)
            {
                throw new MarkedFilesChangedException([file]);
            }
        }

        return copies;
    }

    /// <summary>Puts back what git has reset with the merge that it gave up. Call it when git has ended.</summary>
    /// <param name="exitCode">The exit code of the merge; null when git did not end by itself.</param>
    /// <returns>What could not be put back and where its copy is; null when all of the changes are where they were.</returns>
    public async Task<string?> PutBackAsync(int? exitCode)
    {
        if (exitCode is Done or Conflicts || await OperationHead.IsMergingAsync(_session.Repository, CancellationToken.None))
        {
            return null;
        }

        HashSet<string> kept;
        try
        {
            kept = (await UnseenFiles.ReadAsync(_session, withHead: false, CancellationToken.None)).Marked.ToHashSet(StringComparer.Ordinal);
        }
        catch (Exception exception) when (exception is GitCommandFailedException or GitTimeoutException)
        {
            return string.Join('\n', _copies.Select(copy => $"git may have reset '{copy.Path}'. {PlaceOf(copy)}"));
        }

        var failures = new List<string>();
        foreach (var copy in _copies.Where(copy => !kept.Contains(copy.Path)))
        {
            try
            {
                await PutBackAsync(copy);
            }
            catch (Exception exception) when (exception is GitCommandFailedException or IOException or UnauthorizedAccessException)
            {
                failures.Add($"git reset '{copy.Path}', and Burl could not put its changes back: {exception.Message} {PlaceOf(copy)}");
            }
        }

        return failures.Count > 0 ? string.Join('\n', failures) : null;
    }

    private static string PlaceOf(Copy copy) => $"'git cat-file blob {copy.ObjectId}' prints it as it was.";

    private async Task PutBackAsync(Copy copy)
    {
        var location = Path.Combine(_session.Repository.WorkingTree!, copy.Path);
        var temporary = $"{location}.{Guid.NewGuid():N}.tmp";
        Directory.CreateDirectory(Path.GetDirectoryName(location)!);
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                if (copy.Mode is { } mode && !OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(stream.SafeFileHandle, mode);
                }

                await _session.Repository.Runner.RunStreamingAsync(
                    _session.Repository.Request("cat-file", "blob", copy.ObjectId), (content, token) => content.CopyToAsync(stream, token), CancellationToken.None);
                stream.Flush(flushToDisk: true);
            }

            await FileReplacement.RunAsync(() => File.Move(temporary, location, overwrite: true), CancellationToken.None);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private sealed record Copy(string Path, string ObjectId, UnixFileMode? Mode);
}
