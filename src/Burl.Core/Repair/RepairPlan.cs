namespace Burl.Core.Repair;

/// <summary>What git keeps in a broken object.</summary>
public enum BrokenObjectKind
{
    /// <summary>Its file does not say, and nothing that was looked at names it.</summary>
    Unknown,

    /// <summary>A version of a file.</summary>
    File,

    /// <summary>A directory of a commit.</summary>
    Directory,

    Commit,
}

/// <summary>What has the content of a broken object. It counts only when its checksum is the id of the object.</summary>
public enum ObjectSource
{
    /// <summary>Nothing on this computer that Burl knows of.</summary>
    None,

    /// <summary>The file of the working tree; for a directory all its files, with the commit before.</summary>
    WorkingTree,

    /// <summary>The names and ids in the index.</summary>
    Index,

    /// <summary>The reflog, with the last commit message.</summary>
    Reflog,

    /// <summary>The damaged file itself: it has the whole content, and only its end is wrong.</summary>
    DamagedFile,

    /// <summary>Another copy in the repository, or in one that it uses the objects of. git reads it once the damaged one is away.</summary>
    Repository,
}

/// <summary>An object that git cannot read.</summary>
/// <param name="Id">The id.</param>
/// <param name="Kind">What it is.</param>
/// <param name="Path">The path of a file or directory, empty for the root.</param>
/// <param name="Subject">The first line of the message of a commit.</param>
/// <param name="IsMissing">It has no file at all; otherwise the file is damaged.</param>
/// <param name="Source">What it can be made from.</param>
/// <param name="BorrowedFrom">
/// The directory of another repository that this one uses the objects of, when the damaged file is there. git stores no other
/// one here then, so that repository has to be repaired.
/// </param>
/// <param name="IsInDamagedPack">It is damaged in a pack too. git stores no other one then, also when the content is known.</param>
public sealed record BrokenObject(string Id, BrokenObjectKind Kind, string? Path, string? Subject, bool IsMissing, ObjectSource Source, string? BorrowedFrom, bool IsInDamagedPack);

/// <summary>Whether the index can be written again.</summary>
public enum IndexCondition
{
    /// <summary>It is not damaged.</summary>
    Whole,

    /// <summary>It can be made from the last commit.</summary>
    Repairable,

    /// <summary>git cannot read the last commit, or not all of its directories.</summary>
    HeadUnreadable,

    /// <summary>A merge or another operation is in progress, and its conflicts are only in the index.</summary>
    OperationInProgress,

    /// <summary>In a sparse checkout the files that are left out would look deleted.</summary>
    SparseCheckout,
}

/// <summary>What is damaged in a repository and what a repair would do about it.</summary>
/// <param name="Index">The index.</param>
/// <param name="Objects">The damaged objects, and the missing ones of the last commit and of the index.</param>
/// <param name="SkippedFiles">
/// The files of the working tree that were not looked at, because there are too many or they are too large. They can have
/// what is lost.
/// </param>
public sealed record RepairPlan(IndexCondition Index, IReadOnlyList<BrokenObject> Objects, int SkippedFiles);

/// <summary>What the user agreed to.</summary>
/// <param name="Index">Write the index again.</param>
/// <param name="Objects">The ids of the objects in the plan.</param>
public sealed record RepairRequest(bool Index, IReadOnlyList<string> Objects);

/// <summary>What a repair did.</summary>
/// <param name="Id">Names the copies of the damaged files; <see langword="null"/> when there were none.</param>
/// <param name="CopiesDirectory">Where they are.</param>
/// <param name="KeptUntil">When Burl deletes them.</param>
/// <param name="IsIndexRepaired">The index is written again.</param>
/// <param name="Restored">The objects that git can read again.</param>
/// <param name="Lost">The others. Damaged files of theirs are only in the copies now, so git reports them as missing.</param>
/// <param name="Left">What is still damaged, or missing in the last commit or in the index.</param>
/// <param name="Problem">Why something could not be taken away or stored; <see langword="null"/> when everything could.</param>
public sealed record RepairResult(
    string? Id,
    string? CopiesDirectory,
    DateTimeOffset? KeptUntil,
    bool IsIndexRepaired,
    IReadOnlyList<BrokenObject> Restored,
    IReadOnlyList<BrokenObject> Lost,
    RepairPlan Left,
    string? Problem);

/// <summary>What <c>git fsck</c> says about all objects that the refs, the reflogs and the index lead to.</summary>
/// <param name="IsWhole">git can follow all of them.</param>
/// <param name="Problems">The first problems that it reports.</param>
/// <param name="Count">The number of all problems.</param>
public sealed record RepositoryCheck(bool IsWhole, IReadOnlyList<string> Problems, int Count);

/// <summary>The damaged files could not be copied to Burl's state directory, so nothing was changed.</summary>
public sealed class DamagedFilesNotCopiedException(string directory, Exception inner)
    : Exception($"Nothing was changed: Burl first copies the damaged files to '{directory}', and could not. {inner.Message}", inner);

/// <summary>Other files are damaged than those that the user agreed to repair. Nothing was changed.</summary>
public sealed class RepairOutdatedException()
    : Exception("Nothing was changed: the damage is not the same any more as in the list. Look at the new list, then repair it.");

/// <summary>The repaired files have changed since, so the damaged ones do not come back.</summary>
/// <param name="copiesDirectory">Where the damaged ones are.</param>
public sealed class RepairUndoConflictException(string copiesDirectory)
    : Exception($"Nothing was changed: the repository has been used since the repair, so the files from before would not fit any more. They are in '{copiesDirectory}'.");

/// <summary>No repair has the id: it is unknown, expired or of another repository.</summary>
public sealed class RepairNotFoundException(string id) : Exception($"There is no repair '{id}' to undo; its copies may have expired.");
