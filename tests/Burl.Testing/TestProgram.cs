using System.Diagnostics;

namespace Burl.Testing;

/// <summary>Creates stand-in programs, and runs programs other than git for test setup (for example <c>ssh-keygen</c>). Never used by production code.</summary>
public static class TestProgram
{
    /// <summary>
    /// A program named <paramref name="name"/> in the form the running system starts: <c>name.exe</c> on Windows (which
    /// is found, but does not run), else an executable shell script.
    /// </summary>
    /// <returns>The full path of the program.</returns>
    public static string Create(string directory, string name, string script = "")
    {
        var path = Path.Combine(directory, OperatingSystem.IsWindows() ? name + ".exe" : name);
        File.WriteAllText(path, "#!/bin/sh\n" + script);
        MakeExecutable(path);
        return path;
    }

    public static void MakeExecutable(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, File.GetUnixFileMode(path) | UnixFileMode.UserExecute);
        }
    }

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
