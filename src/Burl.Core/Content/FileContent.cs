namespace Burl.Core.Content;

public enum ContentKind
{
    Text,
    Binary,
    Image,

    /// <summary>Larger than <see cref="ContentOptions.MaxInlineBytes"/>; read again with <c>full</c> to load it.</summary>
    TooLarge,

    /// <summary>A Git LFS pointer whose object is not in the local LFS store.</summary>
    LfsObjectMissing,

    /// <summary>The path does not exist on that side (added or deleted file).</summary>
    Missing,

    /// <summary>The blob exists in history but not locally: a partial clone that never downloaded it.</summary>
    NotDownloaded,

    /// <summary>A submodule: git keeps only the commit that belongs there.</summary>
    Submodule,
}

/// <summary>A Git LFS pointer (<c>version https://git-lfs.github.com/spec/v1</c>).</summary>
/// <param name="Oid">SHA-256 of the real content, lower-case hex.</param>
/// <param name="Size">Size of the real content in bytes.</param>
public sealed record LfsPointer(string Oid, long Size);

/// <summary>Content of one side of a diff, decoded for display.</summary>
/// <param name="Kind">What the content is.</param>
/// <param name="Size">Size in bytes (of the real content for LFS files).</param>
/// <param name="Text">Decoded text when <see cref="Kind"/> is <see cref="ContentKind.Text"/>.</param>
/// <param name="Encoding">Web name of the encoding used to decode <see cref="Text"/>.</param>
/// <param name="HasByteOrderMark">The bytes start with a byte order mark (not part of <see cref="Text"/>).</param>
/// <param name="EncodingSource">How the encoding was chosen.</param>
/// <param name="ImageBase64">Image bytes when <see cref="Kind"/> is <see cref="ContentKind.Image"/>.</param>
/// <param name="MediaType">Media type of an image.</param>
/// <param name="Lfs">The LFS pointer when the content came from (or is missing in) the LFS store.</param>
/// <param name="ContentHash">For working-tree text: hash of the bytes on disk, the base of a save.</param>
/// <param name="IsLossy">
/// For working-tree text: saving it in this encoding would change bytes the user did not touch, because some are not
/// valid in it. Such a file cannot be saved; another encoding may represent it.
/// </param>
/// <param name="SubmoduleCommit">The commit of a submodule: the recorded one, or in the working tree the one that is checked out.</param>
public sealed record FileContent(
    ContentKind Kind,
    long Size,
    string? Text = null,
    string? Encoding = null,
    bool HasByteOrderMark = false,
    EncodingSource? EncodingSource = null,
    string? ImageBase64 = null,
    string? MediaType = null,
    LfsPointer? Lfs = null,
    string? ContentHash = null,
    bool IsLossy = false,
    string? SubmoduleCommit = null);

public enum EncodingSource
{
    ByteOrderMark,
    WorkingTreeEncodingAttribute,
    Utf8,
    Fallback,
    RequestedByUser,
}
