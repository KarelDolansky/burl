using System.Diagnostics;

namespace Burl.Testing;

/// <summary>Runs a program other than git for test setup (for example <c>ssh-keygen</c>). Never used by production code.</summary>
public static class TestProgram
{
    /// <summary>Runs the program and throws when it cannot start or fails.</summary>
    public static void Expect(string workingDirectory, string fileName, params IReadOnlyList<string> arguments)
    {
        var info = new ProcessStartInfo(fileName)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        using var process = Process.Start(info) ?? throw new InvalidOperationException($"{fileName} did not start.");
        process.StandardInput.Close();
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        _ = stdout.GetAwaiter().GetResult();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"{fileName} failed with {process.ExitCode}: {stderr.GetAwaiter().GetResult()}");
        }
    }
}
