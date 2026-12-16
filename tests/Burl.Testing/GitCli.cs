using System.Diagnostics;
using System.Text;

namespace Burl.Testing;

/// <summary>
/// Runs git directly, without Burl's runner and its read-only policy, to build test repositories and to observe what
/// plain git would do. Never used by production code.
/// </summary>
public static class GitCli
{
    /// <summary>Fixed identity of every test commit (fictional).</summary>
    public const string AuthorName = "Alice Example";

    public const string AuthorEmail = "alice@example.com";

    private static readonly string[] InheritedRepositoryVariables =
    [
        "GIT_DIR",
        "GIT_WORK_TREE",
        "GIT_INDEX_FILE",
        "GIT_OBJECT_DIRECTORY",
        "GIT_ALTERNATE_OBJECT_DIRECTORIES",
        "GIT_COMMON_DIR",
        "GIT_OPTIONAL_LOCKS",
    ];

    public static GitCliResult Run(string workingDirectory, IReadOnlyDictionary<string, string>? environment, params IReadOnlyList<string> arguments)
    {
        var info = new ProcessStartInfo("git")
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardErrorEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        };

        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        foreach (var variable in InheritedRepositoryVariables)
        {
            info.Environment.Remove(variable);
        }

        info.Environment["GIT_AUTHOR_NAME"] = AuthorName;
        info.Environment["GIT_AUTHOR_EMAIL"] = AuthorEmail;
        info.Environment["GIT_COMMITTER_NAME"] = AuthorName;
        info.Environment["GIT_COMMITTER_EMAIL"] = AuthorEmail;
        info.Environment["LC_ALL"] = "C";

        foreach (var (key, value) in environment ?? new Dictionary<string, string>())
        {
            info.Environment[key] = value;
        }

        using var process = Process.Start(info) ?? throw new InvalidOperationException("git did not start.");
        process.StandardInput.Close();
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        return new GitCliResult(process.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
    }

    /// <summary>Runs git and returns its trimmed standard output; throws when it fails.</summary>
    public static string Expect(string workingDirectory, IReadOnlyDictionary<string, string>? environment, params IReadOnlyList<string> arguments)
    {
        var result = Run(workingDirectory, environment, arguments);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"git {string.Join(' ', arguments)} failed with {result.ExitCode}: {result.StandardError}");
        }

        return result.StandardOutput.TrimEnd('\n');
    }
}

public sealed record GitCliResult(int ExitCode, string StandardOutput, string StandardError);
