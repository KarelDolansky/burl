using System.Globalization;
using System.Text;

namespace Burl.Testing;

/// <summary>A real git repository in a temp directory, built with plain git. Deleted on dispose.</summary>
public sealed class TestRepository : IDisposable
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
        var directory = Directory.CreateTempSubdirectory("burl-repo-");
        var repository = new TestRepository(directory.FullName);
        repository.Git("init", "--quiet", "--initial-branch", initialBranch);
        return repository;
    }

    public string FullPath(string relativePath) =>
        System.IO.Path.Combine(Path, relativePath.Replace('/', System.IO.Path.DirectorySeparatorChar));

    public TestRepository WriteFile(string relativePath, string content) =>
        WriteFile(relativePath, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content));

    public TestRepository WriteFile(string relativePath, byte[] content)
    {
        var path = FullPath(relativePath);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        return this;
    }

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
        GitCli.Expect(Path, environment, "commit", "--quiet", "--allow-empty", "--message", message);
        return Git("rev-parse", "HEAD");
    }

    /// <summary>Runs plain git in the working tree (any command, for test setup) and returns its trimmed output.</summary>
    public string Git(params IReadOnlyList<string> arguments) => GitCli.Expect(Path, null, arguments);

    /// <summary>Runs plain git in the working tree and returns the result also when it fails (for example a conflicting merge).</summary>
    public GitCliResult TryGit(params IReadOnlyList<string> arguments) => GitCli.Run(Path, null, arguments);

    public TestRepository DeleteFile(string relativePath)
    {
        File.Delete(FullPath(relativePath));
        return this;
    }

    /// <summary>Deletes the repository; a second call does nothing.</summary>
    public void Dispose()
    {
        if (!Directory.Exists(Path))
        {
            return;
        }

        // git writes objects read-only; Windows refuses to delete read-only files.
        foreach (var file in Directory.EnumerateFiles(Path, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(Path, recursive: true);
    }
}
