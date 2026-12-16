namespace Burl.Core.Git;

/// <summary>Type and size of an object, from <c>git cat-file --batch-check</c>.</summary>
/// <param name="ObjectId">Full object id.</param>
/// <param name="Type"><c>blob</c>, <c>tree</c>, <c>commit</c> or <c>tag</c>.</param>
/// <param name="Size">Size of the object content in bytes.</param>
public sealed record GitObjectInfo(string ObjectId, string Type, long Size)
{
    public bool IsBlob => Type == "blob";
}

/// <summary>An object with its content, from <c>git cat-file --batch</c>.</summary>
public sealed record GitObject(GitObjectInfo Info, ReadOnlyMemory<byte> Content);
