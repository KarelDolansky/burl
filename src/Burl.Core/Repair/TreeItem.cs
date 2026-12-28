using System.Text;

namespace Burl.Core.Repair;

/// <summary>What the index or a directory of a commit has at a path.</summary>
/// <param name="Mode">The mode as git writes it into a tree.</param>
/// <param name="ObjectId">The id.</param>
/// <param name="Name">The path or name, each byte as one character: git takes any bytes.</param>
internal sealed record TreeItem(string Mode, string ObjectId, string Name)
{
    public const string DirectoryMode = "40000";
    public const string SubmoduleMode = "160000";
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

    /// <summary>
    /// Reads <c>git ls-files --stage -z</c>, without the paths that have conflicts. With <c>--sparse</c> it has directories that a
    /// sparse checkout leaves out, with a slash at the end.
    /// </summary>
    public static List<TreeItem> ParseIndex(ReadOnlySpan<byte> output) =>
        [.. Records(output).Where(record => record.Fields is [_, _, "0"]).Select(record => new TreeItem(record.Fields[0].TrimStart('0'), record.Fields[1], record.Name.TrimEnd('/')))];

    /// <summary>Reads the content of a tree object: mode, space, name, zero and the bytes of the id. Old programs wrote a zero before the mode of a directory.</summary>
    /// <param name="content">The content.</param>
    /// <param name="idLength">The number of characters of an id.</param>
    /// <returns><see langword="null"/> when it is not that of a tree.</returns>
    public static List<TreeItem>? ParseContent(ReadOnlySpan<byte> content, int idLength)
    {
        var items = new List<TreeItem>();
        while (content.Length > 0)
        {
            var space = content.IndexOf((byte)' ');
            var end = content.IndexOf((byte)0);
            var next = end + 1 + (idLength / 2);
            if (space <= 0 || end <= space + 1 || next > content.Length || content[..space].ContainsAnyExceptInRange((byte)'0', (byte)'7'))
            {
                return null;
            }

            items.Add(new TreeItem(
                Encoding.ASCII.GetString(content[..space]).TrimStart('0'),
                Convert.ToHexStringLower(content[(end + 1)..next]),
                Encoding.Latin1.GetString(content[(space + 1)..end])));
            content = content[next..];
        }

        return items;
    }

    /// <summary>What git writes of it into a tree object.</summary>
    public byte[] ToBytes() => [.. Encoding.Latin1.GetBytes($"{Mode} {Name}\0"), .. Convert.FromHexString(ObjectId)];

    private static IEnumerable<(string[] Fields, string Name)> Records(ReadOnlySpan<byte> output) =>
        Encoding.Latin1.GetString(output)
            .Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(record => record.Split('\t', 2))
            .Where(parts => parts.Length == 2)
            .Select(parts => (parts[0].Split(' '), parts[1]));
}
