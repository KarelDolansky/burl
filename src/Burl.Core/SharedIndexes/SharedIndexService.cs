using System.Collections.Concurrent;
using Burl.Core.Models;
using Burl.Core.Parsing;
using Burl.Core.Repositories;
using Burl.Core.Writing;

namespace Burl.Core.SharedIndexes;

/// <summary>
/// Repositories that git on Windows and git in WSL (or another Linux) both use. Each records other data of the same
/// files, so after one has written the index the other reads every file again. With <c>core.checkStat=minimal</c> in the
/// repository's config both compare only the size and the modification time, which are the same for both.
/// </summary>
public sealed class SharedIndexService
{
    private const string Setting = "core.checkStat";
    private const string Minimal = "minimal";

    /// <summary>
    /// Repositories whose index another system's git wrote at some time, by their common git directory. The next write
    /// of this system's git replaces the traces in the index.
    /// </summary>
    private readonly ConcurrentDictionary<string, bool> _shared = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether another system's git was seen in the repository and its own config leaves <c>core.checkStat</c> unset. A
    /// value in the user's config does not count, because the other git has a different one.
    /// </summary>
    public async Task<bool> NeedsMinimalCheckAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        if (repository.IsBare || repository.IsRemote)
        {
            return false;
        }

        var other = OperatingSystem.IsWindows() ? IndexOrigin.Unix : IndexOrigin.Windows;
        if (!_shared.ContainsKey(repository.CommonDirectory))
        {
            if (await IndexOriginReader.ReadAsync(repository.GitDirectory, cancellationToken) != other)
            {
                return false;
            }

            _shared.TryAdd(repository.CommonDirectory, true);
        }

        var configured = await repository.Runner.RunAsync(
            repository.Request("config", "--local", "--get", Setting) with { SuccessExitCodes = new HashSet<int> { 0, 1 } },
            cancellationToken);
        return configured.ExitCode == 1;
    }

    /// <summary>
    /// Sets <c>core.checkStat=minimal</c> in the repository's config. A changed file that only its other data tells from
    /// the committed one gets the current modification time first, so that git still finds the change.
    /// </summary>
    /// <exception cref="WritesNotAllowedException">The repository defines programs and is not trusted.</exception>
    /// <exception cref="RemoteRepositoryReadOnlyException">The repository was opened over SSH.</exception>
    /// <exception cref="RepositoryLockedException">Another git process is writing the config.</exception>
    public static Task SetMinimalCheckAsync(RepositoryWriter writer, RepositoryContext repository, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(repository);
        if (repository.WorkingTree is not { } workingTree)
        {
            throw new ArgumentException("A bare repository has no working tree.");
        }

        return writer.RunAsync(
            repository,
            async (session, token) =>
            {
                var changed = await ChangedFilesAsync(session, [], token);
                var found = await ChangedFilesAsync(session, [new(Setting, Minimal)], token);
                foreach (var path in changed.Except(found, StringComparer.Ordinal))
                {
                    var location = RepositoryPath.ResolveInWorkingTree(workingTree, path);
                    if (File.Exists(location))
                    {
                        File.SetLastWriteTimeUtc(location, DateTime.UtcNow);
                    }
                }

                await session.RunAsync(["config", "--local", Setting, Minimal], token);
            },
            cancellationToken);
    }

    /// <summary>The files git finds different from the index; it reads those whose recorded data do not match.</summary>
    private static async Task<IEnumerable<string>> ChangedFilesAsync(
        WriteSession session,
        IReadOnlyList<KeyValuePair<string, string>> configOverrides,
        CancellationToken cancellationToken)
    {
        var result = await session.ReadAsync(["status", "--porcelain=v2", "-z", "--untracked-files=no", "--no-renames"], configOverrides, cancellationToken);
        return StatusParser.Parse(result.StandardOutput.Span).Entries
            .Where(entry => entry.Worktree == FileChange.Modified)
            .Select(entry => entry.Path);
    }
}
