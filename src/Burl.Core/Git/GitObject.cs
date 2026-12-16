namespace Burl.Core.Git;

/// <summary>Type and size of an object, from <c>git cat-file --batch-check</c>.</summary>
/// <param name="ObjectId">Full object id.</param>
/// <param name="Type"><c>blob</c>, <c>tree</c>, <c>commit</c>, <c>tag</c>, or <c>submodule</c> for a gitlink.</param>
/// <param name="Size">Size of the object content in bytes; 0 for a gitlink.</param>
public sealed record GitObjectInfo(string ObjectId, string Type, long Size)
{
    public const string SubmoduleType = "submodule";

    public bool IsBlob => Type == "blob";

    /// <summary>A gitlink: the commit of a submodule, stored in another repository, so git prints no content for it.</summary>
    public bool IsSubmodule => Type == SubmoduleType;
}

/// <summary>An object with its content, from <c>git cat-file --batch</c>.</summary>
public sealed record GitObject(GitObjectInfo Info, ReadOnlyMemory<byte> Content);
