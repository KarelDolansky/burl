using System.Globalization;
using System.Text;

namespace Burl.Benchmarks.Generation;

/// <summary>
/// A repository with one long file whose lines were changed by many commits, for the blame target: blame has to walk
/// the whole history to find the owner of every line.
/// </summary>
public static class BlameFileGenerator
{
    public const string FilePath = "src/long-file.txt";

    private const long StartTime = 1_700_000_000;

    /// <summary>Builds the repository in <paramref name="directory"/> (created, must not exist or be empty).</summary>
    /// <param name="directory">Where the repository is created.</param>
    /// <param name="lines">Lines of the file.</param>
    /// <param name="commits">Commits after the first, each changing <paramref name="linesPerCommit"/> lines.</param>
    /// <param name="linesPerCommit">Lines each later commit changes.</param>
    /// <param name="seed">Seed of the line choice, so every run builds the same history.</param>
    public static void Generate(string directory, int lines, int commits, int linesPerCommit, int seed = 7)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(lines, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(commits);
        ArgumentOutOfRangeException.ThrowIfLessThan(linesPerCommit, 1);
        Directory.CreateDirectory(directory);
        if (Directory.EnumerateFileSystemEntries(directory).Any())
        {
            throw new ArgumentException($"{directory} is not empty.");
        }

        GitCommand.Run(directory, "init", "--quiet", "--initial-branch=main");
        var content = Enumerable.Range(1, lines).Select(line => Line(line, 0)).ToArray();
        var random = new Random(seed);
        GitCommand.Run(directory, ["fast-import", "--quiet", "--done"], input =>
        {
            var writer = new FastImportWriter(input);
            writer.Commit("refs/heads/main", 1, StartTime, "Add the long file", null, null, [(FilePath, Join(content))]);
            for (var commit = 1; commit <= commits; commit++)
            {
                for (var i = 0; i < linesPerCommit; i++)
                {
                    var line = random.Next(lines);
                    content[line] = Line(line + 1, commit);
                }

                writer.Commit("refs/heads/main", commit + 1, StartTime + (commit * 60), $"Change {commit}", commit, null, [(FilePath, Join(content))]);
            }

            writer.Flush();
            input.Write("done\n"u8);
        });
        GitCommand.Run(directory, "commit-graph", "write", "--reachable");
    }

    private static string Line(int line, int revision) =>
        string.Create(CultureInfo.InvariantCulture, $"line {line} revision {revision} lorem ipsum dolor sit amet");

    private static string Join(string[] lines)
    {
        var text = new StringBuilder();
        foreach (var line in lines)
        {
            text.Append(line).Append('\n');
        }

        return text.ToString();
    }
}
