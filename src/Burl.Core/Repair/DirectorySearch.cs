using System.Text;

namespace Burl.Core.Repair;

/// <summary>
/// Finds the directories of a commit again when the index is damaged with them. A commit has what the one before it had,
/// except for some files that are in the working tree. Which ones is not known, so all choices are tried: only one of
/// them has the checksum that is the id of the directory.
/// </summary>
internal sealed class DirectorySearch
{
    /// <summary>The choices of one directory that are tried: those of 12 changed files.</summary>
    private const int MaxChoices = 4096;

    /// <summary>The entries that are written for all choices of all directories: some seconds of work.</summary>
    private const long MaxEntries = 20_000_000;

    /// <summary>More damaged objects than a commit of a few files leaves are not tried as the contents of files.</summary>
    private const int MaxUnknown = 8;

    private readonly Func<string, bool> _isWanted;
    private readonly IReadOnlyList<string> _unknown;
    private readonly int _idLength;
    private readonly Node _root = new();
    private readonly Dictionary<string, RebuiltObject> _made = new(StringComparer.Ordinal);
    private long _left = MaxEntries;

    /// <param name="before">The files of the commit before, by path.</param>
    /// <param name="now">What the working tree would be stored as, by path.</param>
    /// <param name="isWanted">Whether a directory with an id is one of those that are looked for.</param>
    /// <param name="unknown">The damaged objects: one can be a version of a file that has been changed again since.</param>
    /// <param name="idLength">The number of characters of an id.</param>
    private DirectorySearch(IEnumerable<TreeItem> before, IEnumerable<TreeItem> now, Func<string, bool> isWanted, IReadOnlyCollection<string> unknown, int idLength)
    {
        _isWanted = isWanted;
        _unknown = unknown.Count <= MaxUnknown ? [.. unknown] : [];
        _idLength = idLength;
        foreach (var item in before)
        {
            _root.At(item.Name).Before = item;
        }

        foreach (var item in now)
        {
            _root.At(item.Name).Now = item;
        }
    }

    /// <returns>The directories that were found, with those in them; empty when none was.</returns>
    /// <inheritdoc cref="DirectorySearch(IEnumerable{TreeItem}, IEnumerable{TreeItem}, Func{string, bool}, IReadOnlyCollection{string}, int)" path="/param"/>
    public static IReadOnlyCollection<RebuiltObject> Find(IEnumerable<TreeItem> before, IEnumerable<TreeItem> now, Func<string, bool> isWanted, IReadOnlyCollection<string> unknown, int idLength)
    {
        var search = new DirectorySearch(before, now, isWanted, unknown, idLength);
        search.Resolve(search._root, string.Empty);
        return search._made.Keys.Any(isWanted) ? search._made.Values : [];
    }

    /// <summary>Tries the choices of a directory, those of the directories in it first.</summary>
    /// <returns>What it can be: what was found, all of the working tree, or what it was before.</returns>
    private TreeItem?[] Resolve(Node node, string name)
    {
        var entries = node.Children
            .Select(child => (Name: child.Key, Node: child.Value, Options: OptionsOf(child.Value, child.Key)))
            .Where(entry => entry.Options.Length > 0)
            .OrderBy(entry => entry.Options.First(option => option is not null)!.SortName, StringComparer.Ordinal)
            .ToList();
        var options = entries.ConvertAll(entry => entry.Options);
        var found = Try(options);
        if (found.Count == 0 && _unknown.Count > 0 && entries.Exists(entry => entry.Node.IsChanged))
        {
            found = Try(entries.ConvertAll(entry => entry.Node.IsChanged ? [.. entry.Options, .. VersionsOf(entry.Node, entry.Name)] : entry.Options));
        }

        var all = Make(options.Select(choices => choices[0]));
        var before = Make(entries.Select(entry => entry.Node.OptionBefore(entry.Name)));
        node.IdBefore = before?.Id;
        foreach (var made in found.Append(all).OfType<RebuiltObject>())
        {
            _made.TryAdd(made.Id, made);
        }

        return [.. found.Append(all).Append(before).Select(made => made is null ? null : new TreeItem(TreeItem.DirectoryMode, made.Id, name)).Distinct()];
    }

    private IEnumerable<TreeItem> VersionsOf(Node node, string name) =>
        _unknown.Select(id => (node.Now ?? node.Before)! with { ObjectId = id, Name = name });

    private TreeItem?[] OptionsOf(Node node, string name)
    {
        var directory = node.Children.Count > 0 ? Resolve(node, name) : [];
        var file = node.IsFile ? new[] { node.Now, node.Before }.Select(item => item is null ? null : item with { Name = name }).Distinct().ToArray() : [];
        TreeItem?[] options = [.. directory.Concat(file).Distinct()];
        return options.Any(option => option is not null) ? options : [];
    }

    /// <summary>All choices when they are not too many, and else the usual ones.</summary>
    private List<RebuiltObject> Try(List<TreeItem?[]> options)
    {
        var count = options.Aggregate(1L, (product, choices) => Math.Min(product * choices.Length, MaxChoices + 1L));
        if (count == 1)
        {
            return Matching([options.Select(choices => choices[0])]);
        }

        if (count <= MaxChoices && count * options.Count <= _left)
        {
            _left -= count * options.Count;
            return Matching(Enumerable.Range(0, (int)count).Select(number => Choose(options, number)));
        }

        // Everything was committed, or only what git knew (commit --all); files that are gone may only be left out of a sparse checkout.
        return Matching(
        [
            options.Select(choices => choices[0]),
            options.Select(choices => choices.Contains(null) ? null : choices[0]),
            options.Select(choices => choices[0] ?? choices[^1]),
            options.Select(choices => choices[0] is null ? choices[^1] : choices.Contains(null) ? null : choices[0]),
        ]);
    }

    /// <summary>The choice with a number: each entry takes a digit of it.</summary>
    private static IEnumerable<TreeItem?> Choose(List<TreeItem?[]> options, int number)
    {
        foreach (var choices in options)
        {
            yield return choices[number % choices.Length];
            number /= choices.Length;
        }
    }

    private List<RebuiltObject> Matching(IEnumerable<IEnumerable<TreeItem?>> choices) =>
        [.. choices.Select(Make).OfType<RebuiltObject>().Where(made => _isWanted(made.Id)).DistinctBy(made => made.Id)];

    /// <returns><see langword="null"/> without entries: git has no empty directories.</returns>
    private RebuiltObject? Make(IEnumerable<TreeItem?> items)
    {
        using var content = new MemoryStream();
        foreach (var item in items.OfType<TreeItem>())
        {
            item.WriteTo(content);
        }

        return content.Length == 0 ? null : RebuiltObject.Of(IndexTrees.Type, content.ToArray(), _idLength, ObjectSource.WorkingTree);
    }

    /// <summary>A file or directory of the commit before or of the working tree.</summary>
    private sealed class Node
    {
        public Dictionary<string, Node> Children { get; } = new(StringComparer.Ordinal);

        public TreeItem? Before { get; set; }

        public TreeItem? Now { get; set; }

        /// <summary>The directory in the commit before.</summary>
        public string? IdBefore { get; set; }

        public bool IsFile => Before is not null || Now is not null;

        /// <summary>A file that the commit may have changed.</summary>
        public bool IsChanged => IsFile && Before != Now;

        public Node At(string path)
        {
            var node = this;
            foreach (var name in path.Split('/'))
            {
                if (!node.Children.TryGetValue(name, out var child))
                {
                    child = new Node();
                    node.Children.Add(name, child);
                }

                node = child;
            }

            return node;
        }

        public TreeItem? OptionBefore(string name) =>
            Before is not null ? Before with { Name = name }
            : IdBefore is not null ? new TreeItem(TreeItem.DirectoryMode, IdBefore, name)
            : null;
    }
}
