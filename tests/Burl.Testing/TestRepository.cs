using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Burl.Testing;

/// <summary>A real git repository in a temp directory, built with plain git. Deleted on dispose.</summary>
public sealed partial class TestRepository : IDisposable
{
    private static readonly DateTimeOffset FirstCommitDate = new(2024, 1, 15, 9, 0, 0, TimeSpan.Zero);

    private int _commitCount;

    private TestRepository(string path)
    {
        Path = path;
    }

    /// <summary>Absolute path of the working tree.</summary>
    public string Path { get; }

    public string GitDirectory => System.IO.Path.Combine(Path, ".git");

    public static TestRepository Create(string initialBranch = "main")
    {
        var directory = Directory.CreateTempSubdirectory("burl-repo-").FullName;
        EmptyRepositories.CopyTo(directory, initialBranch);
        return new TestRepository(directory);
    }

    /// <summary>
    /// A copy in its own temp directory. A test class with an expensive repository builds it once, in a class fixture,
    /// and gives every test a copy.
    /// </summary>
    public TestRepository Copy()
    {
        var copy = new TestRepository(Directory.CreateTempSubdirectory("burl-repo-").FullName) { _commitCount = _commitCount };
        TestDirectory.Copy(Path, copy.Path);

        // The index knows the original files (inode, change time); this makes it match the copied ones.
        copy.Git("status", "--porcelain");
        return copy;
    }

    public string FullPath(string relativePath) =>
        System.IO.Path.Combine(Path, relativePath.Replace('/', System.IO.Path.DirectorySeparatorChar));

    /// <summary>Makes a hook of the repository that git runs.</summary>
    public void WriteHook(string name, string script)
    {
        var hook = System.IO.Path.Combine(GitDirectory, "hooks", name);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(hook)!);
        File.WriteAllText(hook, script.ReplaceLineEndings("\n"));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    /// <summary>From now on git signs every commit, with a program that does not exist.</summary>
    public void SignWithAMissingProgram()
    {
        Git("config", "gpg.program", "burl-no-such-program");
        Git("config", "commit.gpgSign", "true");
    }

    public TestRepository WriteFile(string relativePath, string content) =>
        WriteFile(relativePath, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content));

    public TestRepository WriteFile(string relativePath, byte[] content)
    {
        var path = FullPath(relativePath);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        return this;
    }

    /// <summary>The length of an object id: git 3.0, or a variable for an older one, creates SHA-256 repositories.</summary>
    public static int IdLength { get; } = ReadIdLength();

    /// <summary>Stages everything and commits with a deterministic date (one minute after the previous commit).</summary>
    /// <returns>The full commit id.</returns>
    public string Commit(string message)
    {
        var date = FirstCommitDate.AddMinutes(_commitCount++).ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);
        var environment = new Dictionary<string, string>
        {
            ["GIT_AUTHOR_DATE"] = date,
            ["GIT_COMMITTER_DATE"] = date,
        };

        GitCli.Expect(Path, null, "add", "--all");
        var summary = GitCli.Expect(Path, environment, "-c", $"core.abbrev={IdLength}", "commit", "--allow-empty", "--message", message);
        return CommitSummary.Match(summary) is { Success: true } match
            ? match.Groups["id"].Value
            : throw new InvalidOperationException($"git commit printed no commit id: {summary}");
    }

    private static int ReadIdLength()
    {
        var directory = Directory.CreateTempSubdirectory("burl-id-length-");
        GitCli.Expect(directory.FullName, null, "init", "--quiet");
        var format = GitCli.Expect(directory.FullName, null, "rev-parse", "--show-object-format").Trim();
        directory.Delete(recursive: true);
        return format == "sha256" ? 64 : 40;
    }

    /// <summary>The first line of <c>git commit</c>, for example <c>[main (root-commit) 1f3c…] Initial</c>.</summary>
    [GeneratedRegex(@"^\[.*? (?<id>[0-9a-f]{40,64})\] ")]
    private static partial Regex CommitSummary { get; }

    /// <summary>Writes a commit of HEAD's files with this author and committer line, whatever it says. No ref points to it.</summary>
    public string WriteCommitBy(string identity)
    {
        var file = System.IO.Path.Combine(GitDirectory, "commit-object");
        File.WriteAllText(file, $"tree {Git("rev-parse", "HEAD^{tree}")}\nauthor {identity}\ncommitter {identity}\n\nOdd commit\n");
        return Git("hash-object", "-t", "commit", "-w", "--literally", file);
    }

    /// <summary>The path of a file that git cannot create: with the working tree too long for Windows, elsewhere a name too long for the file system.</summary>
    public static string LongPath { get; } = OperatingSystem.IsWindows()
        ? $"deep/{new string('x', 120)}/{new string('y', 130)}"
        : $"deep/{new string('x', 300)}";

    /// <summary>Commits what is staged together with <see cref="LongPath"/>. No ref points to it; HEAD and the index stay.</summary>
    public string WriteCommitWithLongPath(string message)
    {
        var content = Git("hash-object", "-w", System.IO.Path.Combine(GitDirectory, "HEAD"));
        Git("update-index", "--add", "--cacheinfo", $"100644,{content},{LongPath}");
        var commit = Git("commit-tree", Git("write-tree"), "-p", "HEAD", "-m", message);
        Git("update-index", "--force-remove", LongPath);
        return commit;
    }

    /// <summary>Leaves the file of a loose object empty, as a power failure can, or deletes it.</summary>
    public void DamageObject(string id, bool delete)
    {
        var file = System.IO.Path.Combine(GitDirectory, "objects", id[..2], id[2..]);
        File.SetAttributes(file, FileAttributes.Normal);
        if (delete)
        {
            File.Delete(file);
        }
        else
        {
            File.WriteAllBytes(file, []);
        }
    }

    /// <summary>Whether git keeps each new ref in a file of its own; git 3 and a variable make it create reftable repositories.</summary>
    public bool HasRefFiles => !Directory.Exists(System.IO.Path.Combine(GitDirectory, "reftable"));

    /// <summary>Runs plain git in the working tree (any command, for test setup) and returns its trimmed output.</summary>
    public string Git(params IReadOnlyList<string> arguments) => GitCli.Expect(Path, null, arguments);

    /// <summary>Runs plain git in the working tree and returns the result also when it fails (for example a conflicting merge).</summary>
    public GitCliResult TryGit(params IReadOnlyList<string> arguments) => GitCli.Run(Path, null, arguments);

    public TestRepository DeleteFile(string relativePath)
    {
        File.Delete(FullPath(relativePath));
        return this;
    }

    /// <summary>
    /// Deletes the repository and creates an empty one at the same path. On Windows the working tree itself stays,
    /// because a git process that runs in it keeps it there.
    /// </summary>
    public void Recreate()
    {
        if (OperatingSystem.IsWindows())
        {
            Array.ForEach(Directory.GetDirectories(Path), TestDirectory.Delete);
            Array.ForEach(Directory.GetFiles(Path), File.Delete);
        }
        else
        {
            TestDirectory.Delete(Path);
            Directory.CreateDirectory(Path);
        }

        Git("init", "--quiet", "--initial-branch=main");
    }

    /// <summary>Deletes the repository; a second call does nothing.</summary>
    public void Dispose() => TestDirectory.Delete(Path);
}
