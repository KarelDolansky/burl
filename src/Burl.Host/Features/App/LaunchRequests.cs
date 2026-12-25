using Burl.Core.Compare;
using Burl.Host.Cli;

namespace Burl.Host.Features.App;

/// <summary>Where <c>burl diff</c> points the Changes view; validated by git in the launching process.</summary>
/// <param name="Staged">Focus on the staged changes.</param>
/// <param name="Revision">Full commit id the working tree is compared with; <see langword="null"/> for the usual groups.</param>
/// <param name="RevisionLabel">The revision as typed (<c>HEAD~2</c>), shown in the UI.</param>
/// <param name="Paths">Repository-relative files or directories the view is limited to; empty for all.</param>
public sealed record LaunchTarget(bool Staged, string? Revision, string? RevisionLabel, IReadOnlyList<string> Paths);

/// <summary>Where <c>burl log</c> or <c>burl show</c> points the History view; validated by git in the launching process.</summary>
/// <param name="Revisions">Where the history starts, as typed: revisions, <c>^rev</c> exclusions and ranges.</param>
/// <param name="Paths">Repository-relative files or directories the history is limited to; empty for all.</param>
/// <param name="Commit">Full id of the commit whose detail is shown; <see langword="null"/> for none.</param>
public sealed record HistoryTarget(IReadOnlyList<string> Revisions, IReadOnlyList<string> Paths, string? Commit);

/// <summary>What the file panel of the Files view shows for a <see cref="FilesTarget"/>.</summary>
public enum FilesPanel
{
    /// <summary>The file with the commit of each line (<c>burl blame</c>).</summary>
    Annotate,

    /// <summary>The commits that changed a range of lines (<c>burl log -L</c>).</summary>
    LineHistory,
}

/// <summary>Where <c>burl blame</c> or <c>burl log -L</c> points the Files view; validated by git in the launching process.</summary>
/// <param name="Revision">Full id of the commit whose tree is shown; <see langword="null"/> for HEAD.</param>
/// <param name="Path">Repository-relative path of the file at that commit.</param>
/// <param name="Panel">What the file panel shows.</param>
/// <param name="Line">The line kept in view, or the first line of the range; <see langword="null"/> for none.</param>
/// <param name="EndLine">The last line of the range, within the file; <see langword="null"/> without a range.</param>
public sealed record FilesTarget(string? Revision, string Path, FilesPanel Panel, int? Line, int? EndLine);

/// <summary>Where <c>burl diff a..b</c> or <c>burl diff a...b</c> points the Compare view; validated by git in the launching process.</summary>
/// <param name="A">The first revision as typed (<c>HEAD</c> for an empty side).</param>
/// <param name="B">The second revision as typed (<c>HEAD</c> for an empty side).</param>
/// <param name="Mode">Two-dot for <c>a..b</c>, three-dot for <c>a...b</c>.</param>
public sealed record CompareTarget(string A, string B, CompareMode Mode);

/// <summary>A repository the UI should open because Burl was started for it.</summary>
/// <param name="Path">Absolute directory or file inside the repository.</param>
/// <param name="IsExplicit">
/// The path was given on the command line. An implicit request (the current directory of a launch without a path)
/// is dropped by the UI when the directory is not a repository.
/// </param>
/// <param name="Target">What the Changes view shows; <see langword="null"/> for the Changes view as it is.</param>
/// <param name="History">Open the History view with this target instead of the Changes view.</param>
/// <param name="Files">Open the Files view with this target instead of the Changes view.</param>
/// <param name="Compare">Open the Compare view with this target instead of the Changes view.</param>
public sealed record LaunchRequest(
    string Path,
    bool IsExplicit,
    LaunchTarget? Target = null,
    HistoryTarget? History = null,
    FilesTarget? Files = null,
    CompareTarget? Compare = null)
{
    /// <summary>The request of a launch without a command: its path, or else the current directory.</summary>
    /// <exception cref="LaunchValidationException">No path is given and the current directory is gone.</exception>
    public static LaunchRequest For(LaunchOptions options) => new(DirectoryOf(options), IsExplicit: options.Path is not null);

    /// <summary>Where a launch looks for the repository: its path, or else the current directory.</summary>
    /// <exception cref="LaunchValidationException">No path is given and the current directory is gone.</exception>
    internal static string DirectoryOf(LaunchOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        try
        {
            return options.Path ?? Environment.CurrentDirectory;
        }
        catch (IOException)
        {
            throw new LaunchValidationException("The current directory does not exist any more.");
        }
    }
}

/// <summary>Launch requests waiting for the UI to take them: this launch's own, then forwarded ones.</summary>
internal sealed class LaunchRequests(AppNotifications notifications)
{
    private readonly Lock _lock = new();
    private readonly List<LaunchRequest> _pending = [];

    /// <summary>Queues a request and tells the UI to take it.</summary>
    public void Add(LaunchRequest request)
    {
        lock (_lock)
        {
            _pending.Add(request);
        }

        notifications.Publish(AppNotifications.LaunchRequested);
    }

    /// <summary>Returns the pending requests, oldest first, and forgets them.</summary>
    public IReadOnlyList<LaunchRequest> TakeAll()
    {
        lock (_lock)
        {
            LaunchRequest[] taken = [.. _pending];
            _pending.Clear();
            return taken;
        }
    }
}
