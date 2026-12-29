using System.Text;
using System.Text.RegularExpressions;
using Burl.Core.Parsing;

namespace Burl.Core.Repositories;

/// <summary>
/// Finds a repository whose file HEAD a power failure left empty. git does not take its folder for a repository then, although
/// nothing else is lost, and looks for one in the folders above.
/// </summary>
internal static partial class DamagedHeadFile
{
    public const string Name = "HEAD";

    private const string Heads = "refs/heads/";
    private const string Reference = "ref: ";

    /// <summary>With the reftable format the branch is not in the file, which is only there for older versions of git.</summary>
    private const string InTables = Reference + Heads + ".invalid";

    private static readonly EnumerationOptions AllFiles = new() { AttributesToSkip = 0, IgnoreInaccessible = true, RecurseSubdirectories = true };

    /// <exception cref="HeadDamagedException">HEAD is damaged, and the rest is there.</exception>
    public static void EnsureNone(GitFolder folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        if (!folder.HasObjectsAndRefs || !IsIn(folder.GitDirectory))
        {
            return;
        }

        var choices = ChoicesOf(folder);
        var (line, meaning) = choices switch
        {
            { IsInTables: true } => (InTables, string.Empty),
            { Branch: { } branch } => (LineOfBranch(branch), ", the branch that you were on last"),
            { Commit: { } commit } => (commit, ", the commit that was checked out last, without a branch"),
            _ => (LineOfBranch("<branch>"), ", with the name of the branch that you were on"),
        };
        throw new HeadDamagedException(
            $"The repository in '{folder.Path}' is there, but its file '{Path.Combine(folder.GitDirectory, Name)}' is empty or missing, as after a power failure, so git does not recognize it. "
            + $"Your files, commits and branches are as they were. Choose Repair, or write one line to that file: '{line}'{meaning}.",
            folder.Path,
            choices);
    }

    /// <summary>
    /// Whether HEAD is missing or says nothing. One that is a symbolic link (<c>core.preferSymlinkRefs</c>) leads nowhere when the
    /// branch is packed, and git still reads it. A power failure makes no directory of a file.
    /// </summary>
    public static bool IsIn(string gitDirectory) =>
        new FileInfo(Path.Combine(gitDirectory, Name)).LinkTarget is null
        && !Directory.Exists(Path.Combine(gitDirectory, Name))
        && GitFolder.Read(gitDirectory, Name) is { } head
        && GitFolder.IsBlank(head);

    /// <summary>What the file says for one of the choices.</summary>
    /// <returns><see langword="null"/> when it is none of them.</returns>
    public static string? LineOf(HeadChoices choices, string? branch, string? commit)
    {
        ArgumentNullException.ThrowIfNull(choices);
        return choices.IsInTables ? InTables
            : commit is not null ? (commit == choices.Commit ? commit : null)
            : branch is not null && (choices.Branches.Count == 0 || choices.Branches.Contains(branch, StringComparer.Ordinal)) ? LineOfBranch(branch)
            : null;
    }

    /// <summary>What HEAD can have named, by what else is in the git directory.</summary>
    public static HeadChoices ChoicesOf(GitFolder folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        if (Directory.Exists(Path.Combine(folder.GitDirectory, "reftable")))
        {
            return new HeadChoices(null, null, [], IsInTables: true);
        }

        var elsewhere = BranchesElsewhere(folder);
        var branches = BranchesIn(folder.CommonDirectory).Where(branch => !elsewhere.Contains(branch)).ToList();
        var log = GitFolder.Read(folder.GitDirectory, "logs", Name) ?? string.Empty;
        var commit = ReflogParser.ParseFile(Encoding.UTF8.GetBytes(log)).FirstOrDefault();
        var last = BranchWithLastMove(folder, branches, log) ?? LastCheckout().Matches(log).LastOrDefault()?.Groups["name"].Value;
        var isDetached = IsRebasing(folder.GitDirectory) || (last is not null && !branches.Contains(last, StringComparer.Ordinal));
        return isDetached && commit is not null
            ? new HeadChoices(null, commit, branches, IsInTables: false)
            : new HeadChoices(last ?? (branches.Count == 1 ? branches[0] : null), null, branches, IsInTables: false);
    }

    /// <summary>
    /// git notes what moves HEAD also in the reflog of the branch that it is on, with the same words. That tells more than the last
    /// checkout, which git does not note for a branch without commits.
    /// </summary>
    /// <returns><see langword="null"/> when there is none, or more than one.</returns>
    private static string? BranchWithLastMove(GitFolder folder, List<string> branches, string log)
    {
        var move = LastLineOf(ResetToHead().Replace(log, string.Empty));
        var same = move.Length == 0 ? [] : branches.Where(branch => LastLineOf(GitFolder.Read(folder.CommonDirectory, "logs", "refs", "heads", branch) ?? string.Empty) == move).ToList();
        return same.Count == 1 ? same[0] : null;
    }

    private static string LastLineOf(string log) => log.TrimEnd('\r', '\n').Split('\n')[^1];

    private static string LineOfBranch(string branch) => Reference + Heads + branch;

    /// <summary>git has no branch checked out during a rebase; <c>git am</c> uses one of the same directories, and stays on the branch.</summary>
    private static bool IsRebasing(string gitDirectory) =>
        Directory.Exists(Path.Combine(gitDirectory, "rebase-merge"))
        || (Directory.Exists(Path.Combine(gitDirectory, "rebase-apply")) && !File.Exists(Path.Combine(gitDirectory, "rebase-apply", "applying")));

    /// <summary>The branches with a file, in the file of packed refs, or with a reflog, which git deletes with the branch.</summary>
    private static IEnumerable<string> BranchesIn(string commonDirectory) =>
        NamesIn(Path.Combine(commonDirectory, "refs", "heads"))
            .Concat(NamesIn(Path.Combine(commonDirectory, "logs", "refs", "heads")))
            .Concat((GitFolder.Read(commonDirectory, "packed-refs") ?? string.Empty)
                .Split('\n')
                .Select(line => line.TrimEnd('\r').Split(' ', 2))
                .Where(fields => fields.Length == 2 && fields[1].StartsWith(Heads, StringComparison.Ordinal))
                .Select(fields => fields[1][Heads.Length..]))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);

    private static IEnumerable<string> NamesIn(string directory) =>
        Directory.Exists(directory)
            ? Directory.EnumerateFiles(directory, "*", AllFiles)
                .Where(file => !file.EndsWith(".lock", StringComparison.Ordinal))
                .Select(file => Path.GetRelativePath(directory, file).Replace(Path.DirectorySeparatorChar, '/'))
            : [];

    /// <summary>The branches that other working trees of the repository have checked out: git lets only one have each.</summary>
    private static HashSet<string> BranchesElsewhere(GitFolder folder)
    {
        var worktrees = Path.Combine(folder.CommonDirectory, "worktrees");
        IEnumerable<string> directories = [folder.CommonDirectory, .. Directory.Exists(worktrees) ? Directory.EnumerateDirectories(worktrees) : []];
        return directories
            .Where(directory => Path.GetFullPath(directory) != Path.GetFullPath(folder.GitDirectory))
            .Select(directory => (GitFolder.Read(directory, Name) ?? string.Empty).TrimEnd())
            .Where(head => head.StartsWith(Reference + Heads, StringComparison.Ordinal))
            .Select(head => head[(Reference + Heads).Length..])
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>A stash resets the files to HEAD, which moves no branch.</summary>
    [GeneratedRegex(@"^(?<id>[0-9a-f]+) \k<id> .*\treset: moving to HEAD\r?\n?", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex ResetToHead();

    [GeneratedRegex(
        @"\t(checkout: moving from \S+ to |rebase.*: returning to refs/heads/|Branch: renamed refs/heads/\S+ to refs/heads/)(?<name>\S+)\r?$",
        RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex LastCheckout();
}

/// <summary>What a damaged HEAD can have named.</summary>
/// <param name="Branch">The branch that was checked out last, by the reflog; <see langword="null"/> when a commit was, or nothing tells.</param>
/// <param name="Commit">The commit that was checked out without a branch, as in the middle of a rebase.</param>
/// <param name="Branches">The branches that no other working tree has checked out.</param>
/// <param name="IsInTables">git keeps the branch elsewhere, and there is nothing to choose.</param>
public sealed record HeadChoices(string? Branch, string? Commit, IReadOnlyList<string> Branches, bool IsInTables);

/// <summary>git does not recognize a repository, because its file HEAD is damaged.</summary>
/// <param name="message">What happened, with a way out in a terminal.</param>
/// <param name="repositoryPath">The folder of the repository.</param>
/// <param name="choices">What the file can have said.</param>
public sealed class HeadDamagedException(string message, string repositoryPath, HeadChoices choices) : NotARepositoryException(message)
{
    public string RepositoryPath => repositoryPath;

    public HeadChoices Choices => choices;
}
