using System.Runtime.InteropServices;
using System.Text;

namespace Burl.Core.Writing;

/// <summary>
/// Files that git cannot create because the file system does not take such a long name. git finds that out only when it
/// writes the file, in the middle of its work. A long path of shorter names is no problem.
/// </summary>
internal static partial class LongNames
{
    private const int WindowsLimit = 255;
    private const int NameMax = 3;
    private const char Unreadable = '\uFFFD';

    /// <param name="workingTree">The directory the paths are relative to.</param>
    /// <param name="paths">Files that a write creates or replaces.</param>
    /// <exception cref="NamesTooLongException">git cannot create some of the files.</exception>
    public static void EnsureNone(string workingTree, IEnumerable<string> paths)
    {
        // Without a limit it is -1. Windows counts UTF-16 units, the others bytes.
        var limit = OperatingSystem.IsWindows() ? WindowsLimit : PathConf(workingTree, NameMax);
        if (limit <= 0)
        {
            return;
        }

        var tooLong = paths.Where(path => path.Length * 3 > limit && path.Split('/').Any(IsTooLong))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (tooLong.Count > 0)
        {
            throw new NamesTooLongException(tooLong);
        }

        // The bytes of a name that is not UTF-8 are not known here.
        bool IsTooLong(string name) =>
            (OperatingSystem.IsWindows() ? name.Length : Encoding.UTF8.GetByteCount(name)) > limit && !name.Contains(Unreadable);
    }

    [LibraryImport("libc", EntryPoint = "pathconf", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint PathConf(string path, int name);
}

/// <summary>git cannot create files that the write needs, because their names are too long; nothing was done.</summary>
public sealed class NamesTooLongException(IReadOnlyList<string> paths)
    : Exception($"Nothing was done: git cannot create {FilesInTheWayException.Name(paths)}, because the file system does not take such a long name.")
{
    public IReadOnlyList<string> Paths => paths;
}
