using System.Diagnostics;
using System.Globalization;
using System.Text;
using Burl.Core.Files;
using Burl.Core.Git;
using Burl.Core.Repositories;

namespace Burl.Core.Ssh;

/// <summary>
/// Reads the files of a repository on a server with fixed POSIX commands over ssh (<c>test</c>, <c>wc -c</c>,
/// <c>cat</c>, <c>readlink</c>, <c>cd -P</c>/<c>pwd -P</c>); every path is quoted. Nothing is written.
/// </summary>
public sealed class SshRepositoryFiles(SshDestination destination, SshProgram program, SshOptions options, SshConnections connections, TimeSpan timeout) : IRepositoryFiles
{
    public string Combine(string directory, params string[] relativePaths) =>
        string.Join('/', [directory.Length > 1 ? directory.TrimEnd('/') : directory, .. relativePaths.Select(p => p.Trim('/'))]);

    public async Task<IReadOnlySet<string>> ExistingAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (paths.Count == 0)
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }

        var script = $"for p in {string.Join(' ', paths.Select(PosixShell.Quote))}; do if [ -e \"$p\" ] || [ -L \"$p\" ]; then printf '%s\\0' \"$p\"; fi; done";
        var output = await RunAsync(script, 64 * 1024, cancellationToken);
        var printed = Encoding.UTF8.GetString(output).Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        return paths.Where(printed.Contains).ToHashSet(StringComparer.Ordinal);
    }

    public async Task<StoredFile> ReadAsync(string path, long limit, CancellationToken cancellationToken)
    {
        var script = $"f={PosixShell.Quote(path)}; if [ ! -f \"$f\" ]; then printf 'M\\n'; exit 0; fi; {SizeAndContent(limit)}";
        var (header, content) = Split(await RunAsync(script, limit + 64, cancellationToken));
        return header[0] switch
        {
            "F" => new StoredFile(true, content.Length, content),
            "T" => new StoredFile(true, long.Parse(header[1], CultureInfo.InvariantCulture), null),
            _ => StoredFile.Missing,
        };
    }

    public async Task<WorkingTreeEntry> ReadWorkingTreeAsync(string workingTree, string path, long limit, CancellationToken cancellationToken)
    {
        var script =
            $"top={PosixShell.Quote(workingTree)}; f=\"$top\"/{PosixShell.Quote(path)}; " +
            "real_top=$(cd -P -- \"$top\" && pwd -P) || exit 3; " +
            "real_dir=$(cd -P -- \"$(dirname -- \"$f\")\" 2>/dev/null && pwd -P) || { printf 'M\\n'; exit 0; }; " +
            "case \"$real_dir/\" in \"${real_top%/}\"/*) ;; *) printf 'X\\n'; exit 0;; esac; " +
            "case \"/${real_dir#\"$real_top\"}/\" in */.git/*) printf 'G\\n'; exit 0;; esac; " +
            "if [ -L \"$f\" ]; then printf 'L\\n'; exec readlink -- \"$f\"; fi; " +
            "if [ ! -e \"$f\" ] || [ -d \"$f\" ]; then printf 'M\\n'; exit 0; fi; " +
            "if [ ! -f \"$f\" ]; then printf 'O\\n'; exit 0; fi; " +
            SizeAndContent(limit);
        var (header, content) = Split(await RunAsync(script, limit + 64, cancellationToken));
        return header[0] switch
        {
            "F" => new WorkingTreeEntry(WorkingTreeEntryKind.File, content.Length, content),
            "T" => new WorkingTreeEntry(WorkingTreeEntryKind.TooLarge, long.Parse(header[1], CultureInfo.InvariantCulture), null),
            "L" => new WorkingTreeEntry(WorkingTreeEntryKind.SymbolicLink, 0, content.AsSpan().EndsWith("\n"u8) ? content[..^1] : content),
            "O" => new WorkingTreeEntry(WorkingTreeEntryKind.Other, 0, null),
            "X" => throw new InvalidRepositoryPathException($"The path '{path}' is not allowed: it leads out of the working tree."),
            "G" => throw new InvalidRepositoryPathException($"The path '{path}' is not allowed: it leads into a .git directory."),
            _ => new WorkingTreeEntry(WorkingTreeEntryKind.Missing, 0, null),
        };
    }

    /// <summary>Prints <c>T size</c> for a file above the limit, else <c>F size</c> and the file.</summary>
    private static string SizeAndContent(long limit) =>
        "size=$(wc -c < \"$f\") || exit 4; size=$((size + 0)); " +
        string.Create(CultureInfo.InvariantCulture, $"if [ \"$size\" -gt {limit} ]; then printf 'T %s\\n' \"$size\"; exit 0; fi; ") +
        "printf 'F %s\\n' \"$size\"; exec cat -- \"$f\"";

    private static (string[] Header, byte[] Content) Split(byte[] output)
    {
        var end = Array.IndexOf(output, (byte)'\n');
        if (end < 0)
        {
            throw new Parsing.GitOutputException("The file read on the server printed no header.");
        }

        return (Encoding.ASCII.GetString(output, 0, end).Split(' '), output[(end + 1)..]);
    }

    private async Task<byte[]> RunAsync(string script, long maxOutput, CancellationToken cancellationToken)
    {
        var info = new ProcessStartInfo(program.Locate())
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetTempPath(),
        };
        string[] arguments =
        [
            "-T",
            "-o", "BatchMode=yes",
            "-o", string.Create(CultureInfo.InvariantCulture, $"ConnectTimeout={(int)options.ConnectTimeout.TotalSeconds}"),
            .. connections.CommandOptions(destination),
            .. SshConnections.PortArguments(destination),
            "--", destination.Target,
            "LC_ALL=C; export LC_ALL; " + script,
        ];
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stop.CancelAfter(timeout);
        using var process = new Process { StartInfo = info };
        try
        {
            process.Start();
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw program.Unavailable(ex.Message, ex);
        }

        using var kill = stop.Token.Register(() => ProcessTree.Kill(process));
        process.StandardInput.Close();
        using var output = new MemoryStream();
        var stderr = process.StandardError.ReadToEndAsync(stop.Token);
        try
        {
            var buffer = new byte[81920];
            int read;
            while ((read = await process.StandardOutput.BaseStream.ReadAsync(buffer, stop.Token)) > 0)
            {
                if (output.Length + read > maxOutput)
                {
                    throw new Parsing.GitOutputException("The file read on the server printed more than expected.");
                }

                output.Write(buffer, 0, read);
            }

            await process.WaitForExitAsync(stop.Token);
        }
        catch (Exception) when (stop.IsCancellationRequested)
        {
            await ProcessTree.KillAsync(process);
            cancellationToken.ThrowIfCancellationRequested();
            throw new GitTimeoutException($"Reading files on {destination} did not finish within {timeout.TotalSeconds:0.#} s and was stopped.");
        }
        catch
        {
            await ProcessTree.KillAsync(process);
            throw;
        }

        var errors = await stderr;
        return process.ExitCode switch
        {
            0 => output.ToArray(),
            255 => throw new SshConnectionException(destination, SshConnectionException.Classify(errors), errors),
            _ => throw new GitCommandFailedException($"reading files on {destination}", process.ExitCode, errors),
        };
    }
}
