using System.Text.RegularExpressions;
using Burl.Core.Git;
using Burl.Core.Trust;

namespace Burl.Core.Writing;

/// <summary>The repository defines something that could make git run a program, and the user has not trusted it.</summary>
public sealed class WritesNotAllowedException(TrustAssessment assessment)
    : Exception("This repository has hooks or settings that can make git run programs. Trust it to change it from Burl.")
{
    public TrustAssessment Assessment => assessment;
}

/// <summary>Burl only reads repositories opened over SSH: it neither runs git writes nor changes files there.</summary>
public sealed class RemoteRepositoryReadOnlyException()
    : Exception("This repository was opened over SSH, which Burl only reads. Change it on the server, or open a local clone.")
{
    /// <exception cref="RemoteRepositoryReadOnlyException"><paramref name="repository"/> is remote.</exception>
    public static void ThrowIfRemote(Repositories.RepositoryContext repository)
    {
        ArgumentNullException.ThrowIfNull(repository);
        if (repository.IsRemote)
        {
            throw new RemoteRepositoryReadOnlyException();
        }
    }
}

/// <summary>A local program (external editor, file manager) cannot open the files of a repository opened over SSH.</summary>
public sealed class NotOnThisComputerException()
    : Exception("The files of this repository are on the server, not on this computer.")
{
    /// <exception cref="NotOnThisComputerException"><paramref name="repository"/> is remote.</exception>
    public static void ThrowIfRemote(Repositories.RepositoryContext repository)
    {
        ArgumentNullException.ThrowIfNull(repository);
        if (repository.IsRemote)
        {
            throw new NotOnThisComputerException();
        }
    }
}

/// <summary>Another git process holds a lock file of the repository (for example <c>index.lock</c> or <c>config.lock</c>).</summary>
public sealed class RepositoryLockedException(string message, GitCommandFailedException? inner = null) : Exception(message, inner)
{
    /// <summary>git's messages when it cannot create a lock file because one exists (stable in the C locale).</summary>
    internal static bool IsLockFailure(string standardError) =>
        standardError.Contains(".lock': File exists", StringComparison.Ordinal)
        || (standardError.Contains("could not lock config file", StringComparison.Ordinal) && standardError.Contains("File exists", StringComparison.Ordinal));
}

/// <summary>git does not know who the author or committer is: <c>user.name</c> or <c>user.email</c> is not set.</summary>
public sealed class IdentityMissingException(GitCommandFailedException inner)
    : Exception("git does not know your name and e-mail. Set user.name and user.email in your git config, then try again.", inner)
{
    /// <summary>git's message when the identity is missing (stable in the C locale).</summary>
    internal static bool IsIdentityFailure(string standardError) =>
        standardError.Contains("identity unknown", StringComparison.Ordinal);
}

/// <summary>A repository cannot be created in the directory: it is not empty, already a repository, or in use.</summary>
public sealed class DirectoryNotUsableException(string message) : Exception(message);

/// <summary>git could not clone or create a repository and said why.</summary>
public sealed class RepositoryNotCreatedException(string output, GitCommandFailedException inner)
    : Exception("git could not create the repository.", inner)
{
    /// <summary>git's explanation (its standard error).</summary>
    public string Output => output;
}

/// <summary>
/// git cloned a repository, but could not write all of its files. It leaves the index empty then, so that every file
/// looks deleted, and the deletion staged.
/// </summary>
public sealed class CloneNotCheckedOutException(string directory, string output, GitCommandFailedException inner)
    : Exception($"The repository is in '{directory}', but git could not write all of its files. They look deleted there: do not commit that. Solve what git says, then run 'git restore --source=HEAD --staged --worktree :/' in the folder.", inner)
{
    /// <summary>git's explanation (its standard error).</summary>
    public string Output => output;

    /// <summary>What git says then (stable in the C locale).</summary>
    internal static bool IsReported(string standardError) => standardError.Contains("Clone succeeded, but checkout failed", StringComparison.Ordinal);
}

/// <summary>
/// git cloned a repository with files whose names the file system takes for the same, mostly because they differ only in
/// letter case. Each of them overwrote the one before, git ends with success, and the others look changed.
/// </summary>
public sealed partial class NamesCollideException(string directory, IReadOnlyList<string> paths)
    : Exception($"The repository is in '{directory}', but this file system takes the names {FilesInTheWayException.Name(paths)} for the same, for example because it does not tell upper and lower case apart. So the folder has only one of the files, and the others look changed. Do not commit that change, it would replace one file by the other.")
{
    public IReadOnlyList<string> Paths => paths;

    /// <summary>The files that git names after a clone (stable in the C locale).</summary>
    internal static IReadOnlyList<string> PathsIn(string standardError) =>
        Report().Match(standardError) is { Success: true } report ? [.. report.Groups["path"].Captures.Select(capture => capture.Value)] : [];

    [GeneratedRegex(@"^warning: the following paths have collided [^:]+:\r?\n\r?\n(?:  '(?<path>.+)'\r?\n)+", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex Report();
}

/// <summary>git refused a write and said why (for example local changes that a switch would overwrite).</summary>
public sealed class GitRefusedException(string output, GitCommandFailedException? inner = null)
    : Exception("git refused the change.", inner)
{
    /// <summary>git's explanation (its standard error).</summary>
    public string Output => output;
}

/// <summary>Where the changes are that git put aside.</summary>
public enum StashPlace
{
    /// <summary>The newest one in the list of stashes.</summary>
    List,

    /// <summary>Only a commit, which git could not add to the list.</summary>
    Commit,

    /// <summary>Nowhere: the commit is not in the repository any more.</summary>
    Deleted,
}

/// <summary>git put the local changes aside (<c>merge.autoStash</c>, <c>rebase.autoStash</c>) and did not bring them back.</summary>
public sealed class ChangesPutAsideException : Exception
{
    public ChangesPutAsideException(string commit, StashPlace place, Exception? inner)
        : this(
            "git put your changes aside and did not bring them back. " + place switch
            {
                StashPlace.List => "They are safe in the newest stash, 'autostash'. Look at what git did, then apply the stash.",
                StashPlace.Commit => $"They are safe in the commit {commit}, but not in the list of stashes. Run 'git stash store {commit}', then look at what git did and apply the stash.",
                _ => $"That was some time ago: their commit {commit} is not in the repository any more, because git deletes such commits after two weeks. When git refuses to merge because of them, run 'git update-ref -d MERGE_AUTOSTASH'.",
            },
            commit,
            place,
            inner)
    {
    }

    private ChangesPutAsideException(string message, string commit, StashPlace place, Exception? inner)
        : base(message, inner)
    {
        Commit = commit;
        Place = place;
    }

    /// <summary>git brought them back, but Burl cannot tell whether they are as they were.</summary>
    internal static ChangesPutAsideException NotCompared(string commit, StashPlace place, string reason, IReadOnlyList<string> onlyStaged, Exception? inner) => new(
        $"git brought back the changes that it had put aside, but Burl could not compare them with what they were: {reason.TrimEnd('.')}. "
        + (place == StashPlace.List
            ? "The newest stash, 'autostash', has them too. Look at your files, and delete the stash when they are right."
            : $"The commit {commit} has them too, but it is not in the list of stashes. Run 'git stash store {commit}' to keep it, and look at your files.")
        + (onlyStaged.Count == 0 ? string.Empty : $" Nothing else has the staged {VersionOf(onlyStaged)}."),
        commit,
        place,
        inner);

    /// <summary>git brought them back, but not what was staged of the same files with another content.</summary>
    internal static ChangesPutAsideException WithoutStaged(string commit, StashPlace place, IReadOnlyList<string> paths, Exception? inner) => new(
        $"git brought back the changes that it had put aside, but not the staged {VersionOf(paths)}, which had another content. "
        + (place == StashPlace.List
            ? "Only the newest stash, 'autostash', has that. Delete the stash when you do not need it."
            : $"Only the commit {commit} has that, and it is not in the list of stashes. Run 'git stash store {commit}' to keep it."),
        commit,
        place,
        inner);

    private static string VersionOf(IReadOnlyList<string> paths) => $"{(paths.Count == 1 ? "version" : "versions")} of {FilesInTheWayException.Name(paths)}";

    /// <summary>The stash with the changes.</summary>
    public string Commit { get; }

    public StashPlace Place { get; }

    /// <summary>Why git stopped; empty when that was before Burl started.</summary>
    public string Output => InnerException switch
    {
        null => string.Empty,
        GitRefusedException refused => refused.Output,
        GitCommandFailedException failed => failed.StandardError.Trim(),
        var other => other.Message,
    };
}

/// <summary>git could not replace or delete files that the write has to change; nothing was done.</summary>
public sealed class FilesHeldException(IReadOnlyList<string> paths)
    : Exception($"Nothing was done: another program has {FilesInTheWayException.Name(paths)} open, or the folder is protected against changes. Close the program, then try again.")
{
    public IReadOnlyList<string> Paths => paths;
}

/// <summary>
/// git could not replace or delete files while it changed the working tree, or a filter that it needs for them failed. Some
/// commands go on then and even end with success, others stop part way; the files that are not written look like changes of
/// the user in both cases.
/// </summary>
public sealed partial class FilesNotWrittenException : Exception
{
    private FilesNotWrittenException(string message, string output, bool isDone, Exception? inner)
        : base(message, inner)
    {
        Output = output;
        IsDone = isDone;
    }

    /// <summary>What git wrote.</summary>
    public string Output { get; }

    /// <summary>git went on to the end; otherwise it stopped part way.</summary>
    public bool IsDone { get; }

    /// <summary>Tells what happened from what git wrote.</summary>
    /// <param name="output">What git wrote.</param>
    /// <param name="failure">How git failed; null when it ended as after a success or a stop with conflicts.</param>
    internal static FilesNotWrittenException Of(string output, Exception? failure) => (FilterReport().IsMatch(output), failure) switch
    {
        (true, null) when !StopAtFilter().IsMatch(output) => NotFiltered(output),
        (true, _) => StoppedAtFilter(output, failure),
        (false, null) => Done(output),
        (false, _) => PartWay(output, failure),
    };

    private static FilesNotWrittenException Done(string output) => new(
        "The change was made, but git could not replace or delete some files: another program has them open, their folder is protected against changes, or the disk is full. They have their old content or are missing, and now look like changes of yours. Do not commit them: solve the cause, then discard them.",
        output,
        isDone: true,
        inner: null);

    private static FilesNotWrittenException PartWay(string output, Exception inner) => new(
        "git stopped part way, because it could not replace or delete some files: another program has them open, their folder is protected against changes, or the disk is full. Other files may have their new content already, or be missing, and look like changes of yours. Solve the cause and discard the changes you did not make, then try again.",
        output,
        isDone: false,
        inner);

    private static FilesNotWrittenException NotFiltered(string output) => new(
        "The change was made, but a filter that this repository needs for its files, such as Git LFS, did not return some of them. They are missing and look deleted now. Do not commit that: solve what the filter says, then discard these changes.",
        output,
        isDone: true,
        inner: null);

    private static FilesNotWrittenException StoppedAtFilter(string output, Exception? inner) => new(
        "git stopped part way, because a filter that this repository needs for its files, such as Git LFS, failed. Other files may have their new content already, or be missing, and look like changes of yours. Solve what the filter says and discard the changes you did not make, then try again.",
        output,
        isDone: false,
        inner);

    /// <summary>
    /// Whether git reports a file of the working tree (stable in the C locale). Those of the repository itself have an absolute
    /// path or <c>.git</c>. A file to delete that is a directory now is gone already.
    /// </summary>
    internal static bool IsReported(string standardError) => Report().IsMatch(standardError) || FilterReport().IsMatch(standardError);

    [GeneratedRegex(@"(?:^|\r)(?:error|warning): unable to (?:unlink '(?![^\r\n]*': Is a directory\r?$)|unlink old '|create file |create symlink |write file )(?!\.git/|/|[A-Za-z]:)", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex Report();

    [GeneratedRegex(@"(?:^|\r)(?:fatal: .+: smudge filter .+ failed|error: '.+' was not filtered properly)\r?$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex FilterReport();

    [GeneratedRegex(@"(?:^|\r)fatal: ", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex StopAtFilter();
}

/// <summary>git made the change, but the repository's <c>post-checkout</c> hook failed; git ends with the hook's exit code as its own.</summary>
public class CheckoutHookFailedException(string output, Exception inner)
    : Exception("The change was made, but the post-checkout hook of the repository failed.", inner)
{
    /// <summary>What the hook wrote.</summary>
    public string Output => output;
}
