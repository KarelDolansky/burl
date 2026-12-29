using Burl.Core.Writing;

namespace Burl.Core.Repair;

/// <summary>An object made again from other data. Its id is the checksum of its content, so the same id means the same object.</summary>
/// <param name="Id">The id.</param>
/// <param name="Type"><c>blob</c>, <c>tree</c> or <c>commit</c>.</param>
/// <param name="Content">What git stores after the type and the size.</param>
/// <param name="Source">What it is made from.</param>
internal sealed record RebuiltObject(string Id, string Type, ReadOnlyMemory<byte> Content, ObjectSource Source)
{
    public static RebuiltObject Of(string type, byte[] content, int idLength, ObjectSource source) => new(FileObjectId.Of(type, content, idLength), type, content, source);
}

/// <summary>Makes the directories again that git makes for a commit from the index.</summary>
internal static class IndexTrees
{
    public const string Type = "tree";

    private const char Separator = '/';

    /// <summary>The directory without entries, from which git compares a first commit. It knows it without a file.</summary>
    public static string EmptyOf(int idLength) => FileObjectId.Of(Type, [], idLength);

    /// <param name="items">All entries in the order of the index, which is that of the bytes.</param>
    /// <param name="idLength">The number of characters of an id.</param>
    /// <returns>All directories, the root last; a submodule is an entry like a file.</returns>
    public static List<RebuiltObject> Of(IReadOnlyList<TreeItem> items, int idLength)
    {
        var trees = new List<RebuiltObject>();
        Add(0, items.Count, 0);
        return trees;

        string Add(int start, int end, int prefix)
        {
            using var content = new MemoryStream();
            for (var i = start; i < end;)
            {
                var name = items[i].Name.AsSpan(prefix);
                var slash = name.IndexOf(Separator);
                if (slash < 0)
                {
                    content.Write((items[i] with { Name = name.ToString() }).ToBytes());
                    i++;
                    continue;
                }

                var directory = items[i].Name[..(prefix + slash + 1)];
                var next = i + 1;
                while (next < end && items[next].Name.StartsWith(directory, StringComparison.Ordinal))
                {
                    next++;
                }

                content.Write(new TreeItem(TreeItem.DirectoryMode, Add(i, next, directory.Length), name[..slash].ToString()).ToBytes());
                i = next;
            }

            var tree = RebuiltObject.Of(Type, content.ToArray(), idLength, ObjectSource.Index);
            trees.Add(tree);
            return tree.Id;
        }
    }
}
