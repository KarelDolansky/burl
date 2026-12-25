using System.Runtime.InteropServices;
using System.Text;
using Burl.Core.Repositories;

namespace Burl.Core.Writing;

/// <summary>
/// Files that git cannot create because their path is too long: on Windows without <c>core.longpaths</c>, elsewhere a name
/// that the file system does not take. git finds that out only when it writes the file, in the middle of its work.
/// </summary>
internal static partial class LongPaths
{
    /// <summary>The first length git for Windows does not take, for a file and for a directory it creates.</summary>
    private const int WindowsFile = 260;
    private const int WindowsDirectory = 248;
    private const int WindowsName = 255;

    private const int NameMax = 3;
    private const char Unreadable = '\uFFFD';

    /// <param name="session">The write.</param>
    /// <param name="paths">Files that the write creates or replaces.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="PathsTooLongException">git cannot create some of the files.</exception>
    public static async Task EnsureNoneAsync(WriteSession session, IEnumerable<string> paths, CancellationToken cancellationToken)
    {
        var workingTree = session.Repository.WorkingTree!;
        var tooLong = paths.Distinct(StringComparer.Ordinal).Where(IsTooLong(workingTree, areLongPathsOn: false)).ToList();
        if (tooLong.Count > 0 && OperatingSystem.IsWindows() && RepositoryConfig.IsSet(await session.ReadConfigAsync(cancellationToken), "core.longpaths"))
        {
            tooLong.RemoveAll(path => !IsTooLong(workingTree, areLongPathsOn: true)(path));
        }

        if (tooLong.Count > 0)
        {
            throw new PathsTooLongException([.. tooLong.Order(StringComparer.Ordinal)]);
        }
    }

    /// <summary>Whether git for Windows cannot create a file, whose length counts with that of the working tree.</summary>
    internal static bool IsTooLongForWindows(string workingTree, string path, bool areLongPathsOn)
    {
        var start = workingTree.TrimEnd('/', '\\').Length + 1;
        return path.Split('/').Any(name => name.Length > WindowsName)
            || (!areLongPathsOn && (start + path.Length >= WindowsFile || start + path.LastIndexOf('/') >= WindowsDirectory));
    }

    private static Func<string, bool> IsTooLong(string workingTree, bool areLongPathsOn)
    {
        if (OperatingSystem.IsWindows())
        {
            return path => IsTooLongForWindows(workingTree, path, areLongPathsOn);
        }

        // Without a limit it is -1. The bytes of a name that is not UTF-8 are not known here.
        var limit = PathConf(workingTree, NameMax);
        return path => limit > 0 && path.Length * 3 > limit
            && path.Split('/').Any(name => Encoding.UTF8.GetByteCount(name) > limit && !name.Contains(Unreadable));
    }

    [LibraryImport("libc", EntryPoint = "pathconf", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint PathConf(string path, int name);
}

/// <summary>git cannot create files that the write needs, because their path is too long; nothing was done.</summary>
public sealed class PathsTooLongException(IReadOnlyList<string> paths)
    : Exception($"Nothing was done: git cannot create {FilesInTheWayException.Name(paths)}, because the path is too long. {Advice}")
{
    private static string Advice => OperatingSystem.IsWindows()
        ? "Allow long paths with 'git config core.longpaths true', or move the repository to a folder with a shorter path."
        : "The file system does not take such a name.";

    public IReadOnlyList<string> Paths => paths;
}
