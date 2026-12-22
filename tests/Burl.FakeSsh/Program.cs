using System.Diagnostics;
using System.Text.Json;

// Stands in for the OpenSSH client in tests: parses ssh's arguments as Burl passes them, records them, and runs the
// remote command with a local POSIX sh, as the login shell on the server would. Hosts ending in .example fail the way
// ssh does (exit 255), and so does any host while the file burl-fake-ssh-offline-<host> is in the temp directory.
var options = new List<string>();
var index = 0;
for (; index < args.Length; index++)
{
    var argument = args[index];
    if (argument == "--")
    {
        index++;
        break;
    }

    if (argument is "-o" or "-p" or "-O")
    {
        options.Add(argument + " " + args[++index]);
        continue;
    }

    if (!argument.StartsWith('-'))
    {
        break;
    }

    options.Add(argument);
}

if (index >= args.Length)
{
    Console.Error.WriteLine("usage: ssh [options] -- destination command");
    return 255;
}

var destination = args[index];
var command = string.Join(' ', args.Skip(index + 1));
if (Environment.GetEnvironmentVariable("BURL_FAKE_SSH_LOG") is { Length: > 0 } log)
{
    Append(log, JsonSerializer.Serialize(new { options, destination, command }) + "\n");
}

var host = destination[(destination.IndexOf('@', StringComparison.Ordinal) + 1)..];
switch (host)
{
    case "denied.example":
        Console.Error.WriteLine($"{destination}: Permission denied (publickey).");
        return 255;
    case "unknown.example":
        Console.Error.WriteLine("No ED25519 host key is known for unknown.example and you have requested strict checking.");
        Console.Error.WriteLine("Host key verification failed.");
        return 255;
    case "offline.example":
        Console.Error.WriteLine("ssh: Could not resolve hostname offline.example: Name or service not known");
        return 255;
}

if (File.Exists(Path.Combine(Path.GetTempPath(), "burl-fake-ssh-offline-" + host)))
{
    Console.Error.WriteLine($"ssh: connect to host {host} port 22: Connection refused");
    return 255;
}

var control = options.FirstOrDefault(o => o.StartsWith("-O ", StringComparison.Ordinal));
var socket = options.Where(o => o.StartsWith("-o ControlPath=", StringComparison.Ordinal)).Select(o => o["-o ControlPath=".Length..]).FirstOrDefault();
if (control is not null)
{
    if (control == "-O exit" && socket is not null)
    {
        File.Delete(socket);
    }

    return socket is not null && File.Exists(socket) || control == "-O exit" ? 0 : 255;
}

if (options.Contains("-N"))
{
    if (socket is not null)
    {
        File.WriteAllText(socket, string.Empty);
    }

    return 0;
}

var shell = new ProcessStartInfo(Shell()) { UseShellExecute = false };
shell.ArgumentList.Add("-c");
shell.ArgumentList.Add(command);
if (Environment.GetEnvironmentVariable("BURL_FAKE_SSH_HOME") is { Length: > 0 } home)
{
    shell.Environment["HOME"] = home;
}

var path = Environment.GetEnvironmentVariable("BURL_FAKE_SSH_PATH") is { Length: > 0 } serverPath
    ? serverPath
    : Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
shell.Environment["PATH"] = OperatingSystem.IsWindows() ? Path.GetDirectoryName(shell.FileName) + Path.PathSeparator + path : path;

using var process = Process.Start(shell)!;
process.WaitForExit();
return process.ExitCode;

static string Shell()
{
    if (!OperatingSystem.IsWindows())
    {
        return "/bin/sh";
    }

    var git = new ProcessStartInfo("git", "--exec-path") { RedirectStandardOutput = true, UseShellExecute = false };
    using var process = Process.Start(git)!;
    var execPath = process.StandardOutput.ReadToEnd().Trim();
    process.WaitForExit();
    return Path.GetFullPath(Path.Combine(execPath, "..", "..", "..", "usr", "bin", "sh.exe"));
}

static void Append(string path, string text)
{
    for (var attempt = 0; ; attempt++)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.None);
            stream.Write(System.Text.Encoding.UTF8.GetBytes(text));
            return;
        }
        catch (IOException) when (attempt < 200)
        {
            Thread.Sleep(10);
        }
    }
}
