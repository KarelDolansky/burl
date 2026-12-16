using System.Diagnostics;

namespace Burl.Benchmarks.Generation;

/// <summary>Plain git for building benchmark repositories (writes are the point here), isolated from the machine's config.</summary>
internal static class GitCommand
{
    public static byte[] Run(string directory, params string[] arguments) => Run(directory, arguments, null);

    public static byte[] Run(string directory, string[] arguments, Action<Stream>? writeInput)
    {
        var info = new ProcessStartInfo("git")
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            RedirectStandardInput = writeInput is not null,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        info.Environment["GIT_CONFIG_GLOBAL"] = Path.Combine(Path.GetTempPath(), "burl-benchmarks-no-global-config");
        info.Environment["GIT_AUTHOR_NAME"] = info.Environment["GIT_COMMITTER_NAME"] = "Alice Example";
        info.Environment["GIT_AUTHOR_EMAIL"] = info.Environment["GIT_COMMITTER_EMAIL"] = "alice@example.com";
        using var process = Process.Start(info) ?? throw new InvalidOperationException("git did not start.");
        var stderr = process.StandardError.ReadToEndAsync();
        using var stdout = new MemoryStream();
        var copy = process.StandardOutput.BaseStream.CopyToAsync(stdout);
        if (writeInput is not null)
        {
            using var input = process.StandardInput.BaseStream;
            writeInput(input);
        }

        copy.GetAwaiter().GetResult();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"git {string.Join(' ', arguments)} failed ({process.ExitCode}): {stderr.GetAwaiter().GetResult()}");
        }

        return stdout.ToArray();
    }
}
