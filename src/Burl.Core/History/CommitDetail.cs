using Burl.Core.Diff;

namespace Burl.Core.History;

/// <summary>Who wrote or committed a commit, and when.</summary>
/// <param name="Name">Name, as <c>.mailmap</c> maps it.</param>
/// <param name="Email">E-mail, as <c>.mailmap</c> maps it.</param>
/// <param name="Date">Date with the person's offset.</param>
public sealed record Identity(string Name, string Email, DateTimeOffset Date);

/// <summary>The result of verifying a commit signature (<c>%G?</c>).</summary>
public enum SignatureStatus
{
    /// <summary>The commit is not signed.</summary>
    None,

    /// <summary>A good signature from a trusted key.</summary>
    Good,

    /// <summary>A good signature from a key of unknown validity.</summary>
    GoodUnknownValidity,

    /// <summary>A good signature that has expired.</summary>
    GoodExpiredSignature,

    /// <summary>A good signature made by a key that has expired.</summary>
    GoodExpiredKey,

    /// <summary>A good signature made by a revoked key.</summary>
    GoodRevokedKey,

    /// <summary>The signature does not match the commit.</summary>
    Bad,

    /// <summary>The signature cannot be checked, for example because the key is missing.</summary>
    CannotCheck,
}

/// <summary>A commit's signature.</summary>
/// <param name="Status">Result of the verification.</param>
/// <param name="Signer">The signer as the verification names them; <see langword="null"/> when unknown.</param>
public sealed record CommitSignature(SignatureStatus Status, string? Signer);

/// <summary>A file that changed between two commits (a commit and its first parent, or the two sides of a comparison).</summary>
/// <param name="Type">How it changed.</param>
/// <param name="Path">Path on the new side (the old path for a deletion).</param>
/// <param name="OriginalPath">Path on the old side for a rename or copy.</param>
/// <param name="Similarity">Renames and copies: similarity in percent.</param>
/// <param name="Additions">Added lines; <see langword="null"/> for a binary file.</param>
/// <param name="Deletions">Deleted lines; <see langword="null"/> for a binary file.</param>
public sealed record CommitFileChange(
    ChangeType Type,
    string Path,
    string? OriginalPath,
    int? Similarity,
    int? Additions,
    int? Deletions);

/// <summary>One commit with its message, people, signature and changed files.</summary>
/// <param name="Id">Full commit id.</param>
/// <param name="Parents">Full ids of the parents; empty for a root commit.</param>
/// <param name="Author">Author.</param>
/// <param name="Committer">Committer.</param>
/// <param name="Message">The whole message.</param>
/// <param name="Signature">The verified signature.</param>
/// <param name="Files">Files changed compared with the first parent (with an empty tree for a root commit).</param>
public sealed record CommitDetail(
    string Id,
    IReadOnlyList<string> Parents,
    Identity Author,
    Identity Committer,
    string Message,
    CommitSignature Signature,
    IReadOnlyList<CommitFileChange> Files);
