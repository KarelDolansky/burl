using Burl.Core.Content;

namespace Burl.Host.Cli;

/// <summary><c>burl difftool</c>: two files to compare, checked in the launching process.</summary>
/// <param name="OldFile">Absolute path; <see langword="null"/> when the file was added.</param>
/// <param name="NewFile">Absolute path; <see langword="null"/> when the file was deleted.</param>
/// <param name="Title">The name git gives the compared file, else the file's own name.</param>
/// <param name="OldLabel">Name of the old side.</param>
/// <param name="NewLabel">Name of the new side.</param>
public sealed record DifftoolCommand(string? OldFile, string? NewFile, string Title, string OldLabel, string NewLabel)
{
    /// <summary>What git passes for a side without a file.</summary>
    private static readonly string[] NoFile = ["/dev/null", "nul"];

    /// <param name="arguments">The old file, the new file and, from <c>git difftool</c>, the name of the compared file.</param>
    /// <param name="error">Why the arguments cannot be compared.</param>
    public static DifftoolCommand? Parse(IReadOnlyList<string> arguments, out string? error)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        if (arguments.Count is not (2 or 3))
        {
            error = "burl difftool takes two files and an optional name: burl difftool <old> <new> [<name>].";
            return null;
        }

        var files = arguments.Take(2).Select(file => NoFile.Contains(file, StringComparer.OrdinalIgnoreCase) ? null : Path.GetFullPath(file)).ToArray();
        error = files.All(file => file is null)
            ? "burl difftool needs at least one file."
            : files.OfType<string>().Select(Refusal).FirstOrDefault(refusal => refusal is not null);
        if (error is not null)
        {
            return null;
        }

        return arguments.Count == 3
            ? new DifftoolCommand(files[0], files[1], arguments[2], "Old", "New")
            : new DifftoolCommand(files[0], files[1], Path.GetFileName(files[1] ?? files[0])!, arguments[0], arguments[1]);
    }

    private static string? Refusal(string file) =>
        KindOf(file) switch
        {
            FileKind.Regular => null,
            FileKind.Missing => $"'{file}' does not exist.",
            FileKind.Directory => $"'{file}' is a directory; burl difftool compares two files (run git difftool without --dir-diff).",
            _ => $"'{file}' is not a regular file.",
        };

    private static FileKind KindOf(string file) =>
        FileType.Of(file) is var kind && kind != FileKind.SymbolicLink
            ? kind
            : new FileInfo(file).ResolveLinkTarget(returnFinalTarget: true) is { } target ? FileType.Of(target.FullName) : FileKind.Missing;
}
