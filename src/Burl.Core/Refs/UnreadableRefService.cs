using System.Text;
using Burl.Core.Git;
using Burl.Core.Parsing;
using Burl.Core.Repositories;

namespace Burl.Core.Refs;

/// <summary>
/// Finds the refs that git cannot follow to an object. One of them makes git fail on every command that walks a group
/// of refs (<c>git log --branches</c>), so such a command runs again without them.
/// </summary>
public static class UnreadableRefService
{
    /// <summary>Every ref, but not HEAD: <c>--all</c> has no way to leave out a HEAD that cannot be read.</summary>
    public const string EveryRef = "--glob=refs/*";

    /// <summary>More of them would not fit on a Windows command line, and then little of the repository is readable anyway.</summary>
    private const int MaxSkipped = 100;

    /// <summary>The options that name a group of refs, with the start of the full name that their <c>--exclude</c> leaves out.</summary>
    private static readonly Dictionary<string, string> Groups = new(StringComparer.Ordinal)
    {
        ["--branches"] = "refs/heads/",
        ["--remotes"] = "refs/remotes/",
        ["--tags"] = "refs/tags/",
        [EveryRef] = string.Empty,
    };

    /// <summary>Checks all refs of the repository, those outside branches and tags too.</summary>
    public static async Task<RefCheck> CheckAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        var result = await repository.Runner.RunAsync(repository.Request("for-each-ref", "--format=%(objectname) %(refname)"), cancellationToken);
        var refs = Encoding.UTF8.GetString(result.StandardOutput.Span)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split(' ', 2))
            .Select(fields => (Object: fields[0], Name: fields[1]))
            .ToList();
        var missing = await FindMissingAsync(repository, refs.Select(r => r.Object), cancellationToken);
        return new RefCheck(
            [.. refs.Where(r => !missing.Contains(r.Object)).Select(r => r.Name)],
            [
                .. IgnoredRefParser.Parse(result.StandardError),
                .. refs.Where(r => missing.Contains(r.Object)).Select(r => new UnreadableRef(r.Name, UnreadableRefReason.MissingObject)),
            ]);
    }

    /// <summary>
    /// Reads with arguments that may name groups of refs (<c>--branches</c>, <c>--remotes</c>, <c>--tags</c>,
    /// <see cref="EveryRef"/>). When git fails and some of these refs cannot be read, reads once more without them.
    /// </summary>
    /// <exception cref="GitCommandFailedException">git failed for another reason, or on more than a few refs.</exception>
    public static async Task<T> SkipUnreadableAsync<T>(
        RepositoryContext repository,
        IReadOnlyList<string> arguments,
        Func<IReadOnlyList<string>, Task<T>> readAsync,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(readAsync);
        try
        {
            return await readAsync(arguments);
        }
        catch (GitCommandFailedException) when (arguments.Any(Groups.ContainsKey))
        {
            var refs = await CheckAsync(repository, cancellationToken);
            var readable = arguments.SelectMany(argument => WithoutUnreadable(argument, refs.Unreadable)).ToList();
            if (readable.Count == arguments.Count || readable.Count > arguments.Count + MaxSkipped)
            {
                throw;
            }

            return await readAsync(readable);
        }
    }

    /// <summary>The argument, after an <c>--exclude</c> for each unreadable ref of the group it names.</summary>
    private static IEnumerable<string> WithoutUnreadable(string argument, IReadOnlyList<UnreadableRef> unreadable) =>
        Groups.TryGetValue(argument, out var start)
            ? unreadable
                .Where(r => r.FullName.StartsWith(start, StringComparison.Ordinal))
                .Select(r => "--exclude=" + EscapeGlob(r.FullName[start.Length..]))
                .Append(argument)
            : [argument];

    /// <summary>A name git does not allow can contain the characters of a pattern.</summary>
    private static string EscapeGlob(string name) =>
        string.Concat(name.Select(c => c is '\\' or '*' or '?' or '[' ? "\\" + c : c.ToString()));

    /// <summary>The objects that do not exist or cannot be read, and the tags that lead to such an object.</summary>
    private static async Task<HashSet<string>> FindMissingAsync(RepositoryContext repository, IEnumerable<string> objects, CancellationToken cancellationToken)
    {
        var missing = new HashSet<string>(StringComparer.Ordinal);
        var targets = new Dictionary<string, string>(StringComparer.Ordinal);
        var open = objects.ToHashSet(StringComparer.Ordinal);
        while (open.Count > 0)
        {
            var tags = new List<string>();
            var types = await CatFileAsync(repository, "--batch-check", open, cancellationToken);
            foreach (var line in Encoding.ASCII.GetString(types.Span).Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                switch (line.Split(' '))
                {
                    case [var id, "missing"]:
                        missing.Add(id);
                        break;
                    case [var id, "tag", _]:
                        tags.Add(id);
                        break;
                }
            }

            open.Clear();
            foreach (var (tag, target) in TagTargetParser.Parse((await CatFileAsync(repository, "--batch", tags, cancellationToken)).Span))
            {
                targets[tag] = target;
                if (!targets.ContainsKey(target))
                {
                    open.Add(target);
                }
            }
        }

        missing.UnionWith(targets.Keys.Where(tag => missing.Contains(Follow(tag, targets))).ToList());
        return missing;
    }

    private static string Follow(string tag, Dictionary<string, string> targets)
    {
        var target = tag;
        while (targets.TryGetValue(target, out var next))
        {
            target = next;
        }

        return target;
    }

    private static async Task<ReadOnlyMemory<byte>> CatFileAsync(
        RepositoryContext repository,
        string mode,
        IReadOnlyCollection<string> objects,
        CancellationToken cancellationToken)
    {
        if (objects.Count == 0)
        {
            return ReadOnlyMemory<byte>.Empty;
        }

        using var names = new MemoryStream(Encoding.ASCII.GetBytes(string.Concat(objects.Select(id => id + "\n"))));
        var result = await repository.Runner.RunAsync(repository.Request("cat-file", mode) with { StandardInput = names }, cancellationToken);
        return result.StandardOutput;
    }
}
