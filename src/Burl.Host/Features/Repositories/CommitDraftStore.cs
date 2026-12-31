using System.ComponentModel.DataAnnotations;
using System.Text;
using Burl.Core.Content;
using Burl.Core.Storage;
using Burl.Host.Hosting;

namespace Burl.Host.Features.Repositories;

/// <summary>What the user has written for the next commit.</summary>
/// <param name="Message">The message; null when nothing is written.</param>
/// <param name="Amendment">The commit that the next one replaces; null when it adds one.</param>
public sealed record CommitDraft([property: MaxLength(CommitDraft.MaxMessageLength)] string? Message, CommitAmendment? Amendment)
{
    public const int MaxMessageLength = 1024 * 1024;

    public static readonly CommitDraft None = new(null, null);
}

/// <summary>The user's choice to amend.</summary>
/// <param name="Commit">Full id of the commit to replace; the choice ends when HEAD is another one.</param>
/// <param name="Fills">The message of the commit is still to be read and filled in.</param>
/// <param name="Message">The message that was filled in.</param>
public sealed record CommitAmendment(
    [property: Required, MaxLength(64)] string Commit,
    bool Fills,
    [property: MaxLength(CommitDraft.MaxMessageLength)] string? Message);

/// <summary>
/// Keeps the commit messages being written over a restart, in one file per working tree
/// (<see cref="AppPaths.CommitDraftDirectory"/>). One that did not change for <see cref="Retention"/> is removed.
/// </summary>
internal sealed partial class CommitDraftStore(AppPaths paths, IDamagedFiles damagedFiles, TimeProvider time, ILogger<CommitDraftStore> logger) : IDisposable
{
    public static readonly TimeSpan Retention = TimeSpan.FromDays(90);

    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <param name="location">The working tree.</param>
    /// <param name="cancellationToken">Stops reading.</param>
    public async Task<CommitDraft> GetAsync(string location, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var saved = await JsonFile.ReadOrSetAsideAsync<SavedCommitDraft>(FileOf(location), damagedFiles, cancellationToken: cancellationToken);
            return saved is null ? CommitDraft.None : new CommitDraft(saved.Message, saved.Amendment);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(string location, CommitDraft draft, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (draft == CommitDraft.None)
            {
                Remove(location);
                return;
            }

            PrivateDirectory.Create(paths.CommitDraftDirectory);
            await JsonFile.WriteAsync(FileOf(location), new SavedCommitDraft(location, draft.Message, draft.Amendment), cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Removes the message once it is committed, unless the user has gone on writing: the window can be closed before
    /// it does so. A failure does not make the commit fail.
    /// </summary>
    public async Task ForgetAsync(string location, string committed)
    {
        await _gate.WaitAsync();
        try
        {
            var saved = await JsonFile.ReadOrSetAsideAsync<SavedCommitDraft>(FileOf(location), damagedFiles);
            if (saved?.Message == committed)
            {
                Remove(location);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogForgetFailed(logger, ex);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Removes the messages that did not change for the retention.</summary>
    public void Prune()
    {
        _gate.Wait();
        try
        {
            var directory = new DirectoryInfo(paths.CommitDraftDirectory);
            if (!directory.Exists)
            {
                return;
            }

            var oldest = time.GetUtcNow().UtcDateTime - Retention;
            foreach (var file in directory.EnumerateFiles().Where(file => file.LastWriteTimeUtc < oldest).ToList())
            {
                file.Delete();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    private string FileOf(string location) =>
        Path.Combine(paths.CommitDraftDirectory, ContentHash.Of(Encoding.UTF8.GetBytes(location)) + ".json");

    private void Remove(string location)
    {
        var file = FileOf(location);
        if (File.Exists(file))
        {
            File.Delete(file);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Removing the message of a commit that was made failed")]
    private static partial void LogForgetFailed(ILogger logger, Exception exception);

    /// <param name="Location">The working tree, for a person who reads the file.</param>
    /// <param name="Message">See <see cref="CommitDraft"/>.</param>
    /// <param name="Amendment">See <see cref="CommitDraft"/>.</param>
    private sealed record SavedCommitDraft(string Location, string? Message, CommitAmendment? Amendment);
}
