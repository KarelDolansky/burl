namespace Burl.Core.Repair;

/// <summary>
/// Finds the directories of a commit again when the index is damaged with them. A commit has what the one before it had,
/// except for some files that are in the working tree. Which ones is not known, so all choices are tried: only one of
/// them has the checksum that is the id of the directory.
/// </summary>
internal sealed class DirectorySearch
{
    /// <summary>The choices of one directory that are tried: those of 14 changed files.</summary>
    private const int MaxChoices = 16_384;

    /// <summary>The entries that are written for all choices of all directories: about two seconds of work.</summary>
    private const long MaxEntries = 20_000_000;

    /// <summary>More damaged objects than a commit of a few files leaves are not tried as the contents of files.</summary>
    private const int MaxUnknown = 8;

    private readonly Func<string, bool> _isWanted;
    private readonly IReadOnlyList<string> _unknown;
    private readonly int _idLength;
    private readonly CancellationToken _cancellationToken;
    private readonly Node _root = new();

    /// <summary>How each directory was made, to make it again: the contents of all of them would be too much to keep.</summary>
    private readonly Dictionary<string, (List<TreeItem?[]> Options, int Number)> _made = new(StringComparer.Ordinal);

    private long _left = MaxEntries;

    /// <param name="before">The files and directories of the commit before, by path.</param>
    /// <param name="now">What the working tree would be stored as, by path.</param>
    /// <param name="isWanted">Whether a directory with an id is one of those that are looked for.</param>
    /// <param name="unknown">The damaged objects: one can be a version of a file that has been changed again since.</param>
    /// <param name="idLength">The number of characters of an id.</param>
    /// <param name="cancellationToken">Ends the search.</param>
    private DirectorySearch(
        IReadOnlyList<TreeItem> before,
        IEnumerable<TreeItem> now,
        Func<string, bool> isWanted,
        IReadOnlyCollection<string> unknown,
        int idLength,
        CancellationToken cancellationToken)
    {
        _isWanted = isWanted;
        _unknown = unknown.Count <= MaxUnknown ? [.. unknown] : [];
        _idLength = idLength;
        _cancellationToken = cancellationToken;
        foreach (var item in before.Where(item => !item.IsDirectory))
        {
            _root.At(item.Name).Before = item;
        }

        foreach (var item in now)
        {
            _root.At(item.Name).Now = item;
        }

        foreach (var item in before.Where(item => item.IsDirectory))
        {
            _root.Find(item.Name)?.Directory = item;
        }
    }

    /// <returns>The directories that were found, with those in them; empty when none was.</returns>
    /// <inheritdoc cref="DirectorySearch(IReadOnlyList{TreeItem}, IEnumerable{TreeItem}, Func{string, bool}, IReadOnlyCollection{string}, int, CancellationToken)" path="/param"/>
    public static IReadOnlyCollection<RebuiltObject> Find(
        IReadOnlyList<TreeItem> before,
        IEnumerable<TreeItem> now,
        Func<string, bool> isWanted,
        IReadOnlyCollection<string> unknown,
        int idLength,
        CancellationToken cancellationToken)
    {
        var search = new DirectorySearch(before, now, isWanted, unknown, idLength, cancellationToken);
        search.Resolve(search._root, string.Empty);
        return search.WithContents(search._made.Keys.Where(isWanted));
    }

    /// <summary>Tries the choices of a directory, those of the directories in it first.</summary>
    /// <returns>What the entry with its name can be.</returns>
    private Choices Resolve(Node node, string name)
    {
        var entries = node.Children
            .Select(child => (Node: child.Value, Choices: ChoicesOf(child.Value, child.Key)))
            .Where(entry => entry.Choices.Any is not null)
            .OrderBy(entry => entry.Choices.Any!.SortName, StringComparer.Ordinal)
            .ToList();
        var choices = entries.ConvertAll(entry => entry.Choices);
        var usual = Enumerable.Range(0, Node.UsualCount).Select(number => Make(choices.ConvertAll(choice => new[] { choice.Usual[number] }))).ToList();
        var withFound = Enumerable.Range(0, Node.UsualCount).Select(number => Make(choices.ConvertAll(choice => new[] { choice.Found.FirstOrDefault() ?? choice.Usual[number] })));
        var all = MakeAll(choices.ConvertAll(choice => choice.All))
            ?? MakeAll(choices.ConvertAll(choice => choice.Known))
            ?? MakeAll(choices.ConvertAll(choice => choice.Likely))
            ?? [];
        var versions = _unknown.Count > 0 && entries.Exists(entry => entry.Node.IsChanged)
            ? MakeAll(entries.ConvertAll(entry => entry.Node.IsChanged ? [.. entry.Choices.Likely, .. VersionsOf(entry.Node, entry.Choices.Any!.Name)] : entry.Choices.Likely)) ?? []
            : [];

        return new Choices(
            [.. usual.Concat(withFound).Concat(all).Concat(versions).OfType<string>().Where(_isWanted).Distinct(StringComparer.Ordinal).Select(id => EntryOf(id)!)],
            [.. usual.Select(EntryOf)],
            [.. all.Select(EntryOf)]);

        TreeItem? EntryOf(string? id) => id is null ? null : new TreeItem(TreeItem.DirectoryMode, id, name);
    }

    private IEnumerable<TreeItem> VersionsOf(Node node, string name) =>
        _unknown.Select(id => (node.Now ?? node.Before)! with { ObjectId = id, Name = name });

    /// <summary>A file can have become a directory, and the other way round.</summary>
    private Choices ChoicesOf(Node node, string name)
    {
        var files = node.Usual().Select(item => item is null ? null : item with { Name = name });
        if (node.Children.Count == 0)
        {
            return new Choices([], [.. files], []);
        }

        if (node.IsKept)
        {
            var kept = node.Directory! with { Name = name };
            return new Choices(_isWanted(kept.ObjectId) ? [kept] : [], [.. Enumerable.Repeat(kept, Node.UsualCount)], []);
        }

        var directory = Resolve(node, name);
        return directory with { Usual = [.. directory.Usual.Zip(files, (first, second) => first ?? second)] };
    }

    /// <summary>Makes the directory with each choice of its entries.</summary>
    /// <returns>The ids; <see langword="null"/> when they are too many. The directories to come always have half of the work left.</returns>
    private List<string>? MakeAll(List<TreeItem?[]> options)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        var count = options.Aggregate(1L, (product, each) => Math.Min(product * each.Length, MaxChoices + 1L));
        if (count > MaxChoices || count * options.Count > _left / 2)
        {
            return null;
        }

        _left -= count * options.Count;
        var contents = ContentsOf(options);
        return [.. Enumerable.Range(0, (int)count).Select(number => Make(options, contents, number)).OfType<string>().Distinct(StringComparer.Ordinal)];
    }

    private string? Make(List<TreeItem?[]> options) => Make(options, ContentsOf(options), 0);

    /// <returns>The id; <see langword="null"/> without entries: git has no empty directories.</returns>
    private string? Make(List<TreeItem?[]> options, List<byte[][]> contents, int number)
    {
        if (Build(contents, number) is not { } made)
        {
            return null;
        }

        _made.TryAdd(made.Id, (options, number));
        return made.Id;
    }

    private RebuiltObject? Build(List<byte[][]> contents, int number)
    {
        using var content = new MemoryStream();
        foreach (var entry in Choose(contents, number))
        {
            content.Write(entry);
        }

        return content.Length == 0 ? null : RebuiltObject.Of(IndexTrees.Type, content.ToArray(), _idLength, ObjectSource.WorkingTree);
    }

    private static List<byte[][]> ContentsOf(List<TreeItem?[]> options) => options.ConvertAll(choices => Array.ConvertAll(choices, item => item?.ToBytes() ?? []));

    /// <summary>The choice with a number: each entry takes a digit of it.</summary>
    private static IEnumerable<T> Choose<T>(List<T[]> options, int number)
    {
        foreach (var choices in options)
        {
            yield return choices[number % choices.Length];
            number /= choices.Length;
        }
    }

    private List<RebuiltObject> WithContents(IEnumerable<string> ids)
    {
        var waiting = new Queue<string>(ids);
        var found = new Dictionary<string, RebuiltObject>(StringComparer.Ordinal);
        while (waiting.TryDequeue(out var id))
        {
            if (found.ContainsKey(id) || !_made.TryGetValue(id, out var made))
            {
                continue;
            }

            found.Add(id, Build(ContentsOf(made.Options), made.Number)!);
            foreach (var directory in Choose(made.Options, made.Number).OfType<TreeItem>().Where(item => item.IsDirectory))
            {
                waiting.Enqueue(directory.ObjectId);
            }
        }

        return [.. found.Values];
    }

    /// <summary>What an entry of a directory can be; <see langword="null"/> when it is not there.</summary>
    /// <param name="Found">The directories among them that are looked for.</param>
    /// <param name="Usual">What it is in each of the usual commits, in the order of <see cref="Node.Usual"/>.</param>
    /// <param name="Others">What else a directory can be when none was found.</param>
    private sealed record Choices(TreeItem[] Found, TreeItem?[] Usual, TreeItem?[] Others)
    {
        public TreeItem?[] Likely { get; } = [.. Found.Append(Usual[0]).Append(Usual[^1]).Distinct()];

        public TreeItem?[] Known => [.. Found.Concat(Usual).Distinct()];

        public TreeItem?[] All => [.. (Found.Length == 0 ? Usual.Concat(Others) : Found.Concat(Usual)).Distinct()];

        public TreeItem? Any => Found.Concat(Usual).FirstOrDefault(item => item is not null);
    }

    /// <summary>A file or directory of the commit before or of the working tree.</summary>
    private sealed class Node
    {
        public const int UsualCount = 5;

        public Dictionary<string, Node> Children { get; } = new(StringComparer.Ordinal);

        public TreeItem? Before { get; set; }

        public TreeItem? Now { get; set; }

        /// <summary>The directory in the commit before.</summary>
        public TreeItem? Directory { get; set; }

        /// <summary>A directory in which nothing has changed.</summary>
        public bool IsKept => Directory is not null && Children.Values.All(child => child.Children.Count == 0 ? !child.IsChanged : child.IsKept);

        /// <summary>A file that the commit may have changed.</summary>
        public bool IsChanged => Before != Now;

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

        public Node? Find(string path)
        {
            var node = this;
            foreach (var name in path.Split('/'))
            {
                node = node?.Children.GetValueOrDefault(name);
            }

            return node;
        }

        /// <summary>
        /// The file in the usual commits: of everything, and of only what git knew (commit --all), each also when the files that
        /// are gone are only left out of a sparse checkout; and before.
        /// </summary>
        public TreeItem?[] Usual()
        {
            var known = Before is null ? null : Now;
            return [Now, known, Now ?? Before, known ?? Before, Before];
        }
    }
}
