using System.Collections.Concurrent;
using Burl.Core.Git;
using Burl.Core.Remotes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Burl.Core.Writing;

/// <summary>
/// Creates repositories: a clone of another one, or an empty one. There is no repository to trust or to wait for yet, so
/// the commands do not go through <see cref="RepositoryWriter"/>; <see cref="WriteCommandPolicy"/> checks them the same way.
/// git runs in the root directory, where it finds no repository whose config could apply.
/// </summary>
public sealed partial class RepositoryCreator(IGitRunner runner, IOptions<GitOptions> options, ILogger<RepositoryCreator> logger)
{
    private readonly ConcurrentDictionary<string, TaskCompletionSource> _running =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    /// <summary>
    /// Clones a repository into <paramref name="directory"/> and checks out its default branch. A clone that was cancelled
    /// or came to a standstill leaves nothing behind.
    /// </summary>
    /// <param name="source">A URL git reaches over the network, or the absolute path of a repository on this computer.</param>
    /// <param name="directory">Absolute path; the directory must be empty or not exist.</param>
    /// <param name="progress">Receives git's progress lines.</param>
    /// <param name="cancellationToken">Cancels the clone.</param>
    /// <returns>The full path of the new repository.</returns>
    /// <exception cref="ArgumentException">The source is neither a network URL nor an existing path, or the directory is not absolute.</exception>
    /// <exception cref="DirectoryNotUsableException">The directory is not empty, or a repository is being created in it.</exception>
    /// <exception cref="RemoteAuthenticationFailedException">The remote refused or needed credentials.</exception>
    /// <exception cref="CloneNotCheckedOutException">The repository is there, but not all of its files.</exception>
    /// <exception cref="NamesCollideException">The repository is there, but its files have names that the file system takes for the same.</exception>
    /// <exception cref="RepositoryNotCreatedException">git failed and said why.</exception>
    public async Task<string> CloneAsync(string source, string directory, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        source = source.Trim();
        if (!RemoteUrl.IsNetwork(source) && !(Path.IsPathFullyQualified(source) && Path.Exists(source)))
        {
            throw new ArgumentException("Type an https:// or ssh:// URL, host:path, or the full path of a repository on this computer.");
        }

        var target = FullPath(directory);
        using var reservation = Reserve(target);
        var existed = Directory.Exists(target);
        if (existed && Directory.EnumerateFileSystemEntries(target).Any())
        {
            throw new DirectoryNotUsableException($"'{target}' is not empty. Choose another folder for the clone.");
        }

        try
        {
            var result = await RunAsync(target, ["clone", "--progress", "--no-recurse-submodules", source, target], options.Value.NetworkTimeout, progress, cancellationToken);
            return NamesCollideException.PathsIn(result.StandardError) is { Count: > 0 } colliding ? throw new NamesCollideException(target, colliding) : target;
        }
        catch (Exception ex) when (ex is OperationCanceledException or GitTimeoutException)
        {
            RemoveUnfinished(target, existed);
            throw;
        }
    }

    /// <summary>Creates an empty repository in <paramref name="directory"/>, whose files (if any) stay and become untracked.</summary>
    /// <param name="directory">Absolute path; it is created when it does not exist.</param>
    /// <param name="cancellationToken">Request aborted before git started.</param>
    /// <returns>The full path of the new repository.</returns>
    /// <exception cref="ArgumentException">The directory is not absolute.</exception>
    /// <exception cref="DirectoryNotUsableException">The directory already is a repository, or one is being created in it.</exception>
    /// <exception cref="RepositoryNotCreatedException">git failed and said why.</exception>
    public async Task<string> InitializeAsync(string directory, CancellationToken cancellationToken)
    {
        var target = FullPath(directory);
        using var reservation = Reserve(target);
        if (Path.Exists(Path.Combine(target, ".git")))
        {
            throw new DirectoryNotUsableException($"'{target}' already is a repository. Open it instead.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        await RunAsync(target, ["init", "--quiet", target], timeout: null, progress: null, CancellationToken.None);
        return target;
    }

    /// <summary>Waits until no repository is being created. For the end of the application, once it takes no more requests.</summary>
    public Task CompleteAsync() => Task.WhenAll(_running.Values.Select(running => running.Task));

    private async Task<GitResult> RunAsync(string target, IReadOnlyList<string> command, TimeSpan? timeout, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        var request = new GitRequest(Path.GetPathRoot(target)!, command)
        {
            Writes = true,
            Timeout = timeout,
            StandardErrorProgress = progress,
        };
        try
        {
            return await runner.RunAsync(request, cancellationToken);
        }
        catch (GitCommandFailedException failed) when (RemoteAuthenticationFailedException.IsAuthenticationFailure(failed.StandardError))
        {
            throw new RemoteAuthenticationFailedException(failed.StandardError.Trim(), failed);
        }
        catch (GitCommandFailedException failed) when (CloneNotCheckedOutException.IsReported(failed.StandardError))
        {
            throw new CloneNotCheckedOutException(target, failed.StandardError.Trim(), failed);
        }
        catch (GitCommandFailedException failed)
        {
            throw new RepositoryNotCreatedException(failed.StandardError.Trim(), failed);
        }
        finally
        {
            await StateFiles.FlushAsync(Path.Combine(target, ".git"));
        }
    }

    private static string FullPath(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        return Path.IsPathFullyQualified(directory)
            ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory))
            : throw new ArgumentException("Type the full path of the folder.");
    }

    /// <summary>Two clones into one directory would each remove what the other has written.</summary>
    private Reservation Reserve(string target)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return _running.TryAdd(target, done)
            ? new Reservation(this, target, done)
            : throw new DirectoryNotUsableException($"A repository is already being created in '{target}'.");
    }

    /// <summary>git removes an unfinished clone itself when it is asked to end, which Windows cannot do: there it is killed.</summary>
    private void RemoveUnfinished(string target, bool existed)
    {
        try
        {
            if (!Directory.Exists(target))
            {
                return;
            }

            if (OperatingSystem.IsWindows())
            {
                // git marks object files read-only, and Windows does not delete those.
                var everywhere = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
                foreach (var file in Directory.EnumerateFiles(target, "*", everywhere))
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                }
            }

            if (!existed)
            {
                Directory.Delete(target, recursive: true);
                return;
            }

            foreach (var entry in new DirectoryInfo(target).EnumerateFileSystemInfos())
            {
                if (entry is DirectoryInfo { LinkTarget: null } directory)
                {
                    directory.Delete(recursive: true);
                }
                else
                {
                    entry.Delete();
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogNotRemoved(logger, ex, target);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The unfinished clone in {Directory} could not be removed")]
    private static partial void LogNotRemoved(ILogger logger, Exception exception, string directory);

    private sealed class Reservation(RepositoryCreator creator, string target, TaskCompletionSource done) : IDisposable
    {
        public void Dispose()
        {
            creator._running.TryRemove(target, out _);
            done.TrySetResult();
        }
    }
}
