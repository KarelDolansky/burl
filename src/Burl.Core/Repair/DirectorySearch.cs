using Burl.Core.Writing;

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

    /// <summary>The entries of all choices of a directory from which it pays to use all processors.</summary>
    private const long ManyEntries = 20_000;

    /// <summary>More damaged objects than a commit of a few files leaves are not tried as the contents of files.</summary>
    private const int MaxUnknown = 8;

    private readonly Func<string, bool> _isWanted;
    private readonly IReadOnlyList<string> _unknown;
    private readonly int _idLength;
    private readonly CancellationToken _cancellationToken;
    private readonly Node _root = new();

    /// <summary>How each directory was made, to make it again: the contents of all of them would be too much to keep.</summary>
    private readonly Dictionary<string, (List<TreeItem?[]> Options, int Number)> _made = new(StringComparer.Ordinal);

    private readonly SearchBudget _budget;

    /// <param name="before">The files and directories of the commit before, by path.</param>
    /// <param name="now">What the working tree would be stored as, by path.</param>
    /// <param name="isWanted">Whether a directory with an id is one of those that are looked for.</param>
    /// <param name="unknown">The damaged objects: one can be a version of a file that has been changed again since.</param>
    /// <param name="idLength">The number of characters of an id.</param>
    /// <param name="budget">What the search may use.</param>
    /// <param name="cancellationToken">Ends the search.</param>
    private DirectorySearch(
        IReadOnlyList<TreeItem> before,
        IEnumerable<TreeItem> now,
        Func<string, bool> isWanted,
        IReadOnlyCollection<string> unknown,
        int idLength,
        SearchBudget budget,
        CancellationToken cancellationToken)
    {
        _budget = budget;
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
            var node = _root.At(item.Name);
            if (node.Children.Count == 0)
            {
                // It could not be read, or all in it has gone too.
                node.Before = item;
            }
            else
            {
                node.Directory = item;
            }
        }
    }

    /// <returns>The directories that were found, with those in them; empty when none was.</returns>
    /// <inheritdoc cref="DirectorySearch(IReadOnlyList{TreeItem}, IEnumerable{TreeItem}, Func{string, bool}, IReadOnlyCollection{string}, int, SearchBudget, CancellationToken)" path="/param"/>
    public static IReadOnlyCollection<RebuiltObject> Find(
        IReadOnlyList<TreeItem> before,
        IEnumerable<TreeItem> now,
        Func<string, bool> isWanted,
        IReadOnlyCollection<string> unknown,
        int idLength,
        SearchBudget budget,
        CancellationToken cancellationToken)
    {
        var search = new DirectorySearch(before, now, isWanted, unknown, idLength, budget.Share(), cancellationToken);
        search.Resolve(search._root, string.Empty);
        budget.TakeBack(search._budget);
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
    /// <returns>The ids; <see langword="null"/> when they are too many.</returns>
    private List<string>? MakeAll(List<TreeItem?[]> options)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        var count = options.Aggregate(1L, (product, each) => Math.Min(product * each.Length, MaxChoices + 1L));
        if (count > MaxChoices || !_budget.TryTake(count * (options.Count + SearchBudget.EntriesOfAChoice)))
        {
            return null;
        }

        var contents = ContentsOf(options);
        var numbers = Enumerable.Range(0, (int)count);
        var ids = count * options.Count < ManyEntries
            ? numbers.Select(number => IdOf(contents, number)).ToList()
            : [.. numbers.AsParallel().AsOrdered().WithCancellation(_cancellationToken).Select(number => IdOf(contents, number))];
        foreach (var (number, id) in ids.Index())
        {
            if (id is not null)
            {
                _made.TryAdd(id, (options, number));
            }
        }

        return [.. ids.OfType<string>().Distinct(StringComparer.Ordinal)];
    }

    private string? Make(List<TreeItem?[]> options)
    {
        var id = IdOf(ContentsOf(options), 0);
        if (id is not null)
        {
            _made.TryAdd(id, (options, 0));
        }

        return id;
    }

    /// <returns><see langword="null"/> without entries: git has no empty directories.</returns>
    private string? IdOf(List<byte[][]> contents, int number)
    {
        var size = Choose(contents, number).Sum(entry => (long)entry.Length);
        if (size == 0)
        {
            return null;
        }

        using var hash = FileObjectId.Create(IndexTrees.Type, _idLength, size);
        foreach (var entry in Choose(contents, number))
        {
            hash.AppendData(entry);
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    /// <summary>What git writes for the choices. Entries next to each other without a choice are one.</summary>
    private static List<byte[][]> ContentsOf(List<TreeItem?[]> options)
    {
        var contents = new List<byte[][]>();
        var fixedOnes = new MemoryStream();
        foreach (var choices in options)
        {
            if (choices.Length == 1)
            {
                fixedOnes.Write(BytesOf(choices[0]));
                continue;
            }

            contents.Add([fixedOnes.ToArray()]);
            contents.Add(Array.ConvertAll(choices, BytesOf));
            fixedOnes.SetLength(0);
        }

        contents.Add([fixedOnes.ToArray()]);
        return contents;

        static byte[] BytesOf(TreeItem? item) => item?.ToBytes() ?? [];
    }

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

            found.Add(id, RebuiltObject.Of(IndexTrees.Type, [.. Choose(ContentsOf(made.Options), made.Number).SelectMany(entry => entry)], _idLength, ObjectSource.WorkingTree));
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

/// <summary>
/// Limits the work of searches by the entries that they write. No step takes more than half of what is left, and no search more
/// than half of what the ones before it have left, so there is always some for the next.
/// </summary>
internal sealed class SearchBudget(long entries = SearchBudget.Default)
{
    /// <summary>To start and end a checksum takes as long as this many entries.</summary>
    public const int EntriesOfAChoice = 50;

    /// <summary>A few seconds of work.</summary>
    private const long Default = 60_000_000;

    private long _left = entries;

    public bool TryTake(long entries)
    {
        if (entries > _left / 2)
        {
            return false;
        }

        _left -= entries;
        return true;
    }

    /// <summary>The part of one search.</summary>
    public SearchBudget Share()
    {
        var half = _left / 2;
        _left -= half;
        return new SearchBudget(half);
    }

    /// <summary>What a search has not used is there for the next one.</summary>
    public void TakeBack(SearchBudget share) => _left += share._left;
}
