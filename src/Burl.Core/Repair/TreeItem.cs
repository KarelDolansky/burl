using System.Text;

namespace Burl.Core.Repair;

/// <summary>What the index or a directory of a commit has at a path.</summary>
/// <param name="Mode">The mode as git writes it into a tree.</param>
/// <param name="ObjectId">The id.</param>
/// <param name="Name">The path or name, each byte as one character: git takes any bytes.</param>
internal sealed record TreeItem(string Mode, string ObjectId, string Name)
{
    public const string DirectoryMode = "40000";

    private const string SubmoduleMode = "160000";
    public const string LinkMode = "120000";
    public const string FileMode = "100644";
    public const string ProgramMode = "100755";

    public bool IsDirectory => Mode == DirectoryMode;

    /// <summary>The commit of another repository, which this one does not have.</summary>
    public bool IsSubmodule => Mode == SubmoduleMode;

    public bool IsLink => Mode == LinkMode;

    /// <param name="mode">The mode.</param>
    /// <param name="objectId">The id.</param>
    /// <param name="path">The path as text.</param>
    public static TreeItem At(string mode, string objectId, string path) => new(mode, objectId, Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(path)));

    /// <summary>git sorts a directory as if its name ended with a slash.</summary>
    public string SortName => IsDirectory ? Name + '/' : Name;

    public string Path => Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(Name));

    /// <summary>Reads <c>git ls-files --stage -z</c>, without the paths that have conflicts.</summary>
    public static List<TreeItem> ParseIndex(ReadOnlySpan<byte> output) =>
        [.. Records(output).Where(record => record.Fields is [_, _, "0"]).Select(record => new TreeItem(record.Fields[0], record.Fields[1], record.Name))];

    /// <summary>Reads <c>git ls-tree -z</c>, with or without <c>-r -t</c>.</summary>
    public static List<TreeItem> ParseTree(ReadOnlySpan<byte> output) =>
        [.. Records(output).Where(record => record.Fields.Length == 3).Select(record => new TreeItem(record.Fields[0].TrimStart('0'), record.Fields[2], record.Name))];

    /// <summary>Reads the content of a tree object: mode, space, name, zero and the bytes of the id.</summary>
    /// <param name="content">The content.</param>
    /// <param name="idLength">The number of characters of an id.</param>
    public static List<TreeItem> ParseContent(ReadOnlySpan<byte> content, int idLength)
    {
        var items = new List<TreeItem>();
        while (content.Length > 0)
        {
            var space = content.IndexOf((byte)' ');
            var end = content.IndexOf((byte)0);
            items.Add(new TreeItem(
                Encoding.ASCII.GetString(content[..space]),
                Convert.ToHexStringLower(content.Slice(end + 1, idLength / 2)),
                Encoding.Latin1.GetString(content[(space + 1)..end])));
            content = content[(end + 1 + (idLength / 2))..];
        }

        return items;
    }

    /// <summary>Writes it as git does into a tree object.</summary>
    public void WriteTo(Stream content)
    {
        content.Write(Encoding.Latin1.GetBytes($"{Mode} {Name}\0"));
        content.Write(Convert.FromHexString(ObjectId));
    }

    private static IEnumerable<(string[] Fields, string Name)> Records(ReadOnlySpan<byte> output) =>
        Encoding.Latin1.GetString(output)
            .Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(record => record.Split('\t', 2))
            .Where(parts => parts.Length == 2)
            .Select(parts => (parts[0].Split(' '), parts[1]));
}
