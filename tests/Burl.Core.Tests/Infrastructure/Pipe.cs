using System.Diagnostics;

namespace Burl.Core.Tests.Infrastructure;

/// <summary>A pipe in a folder, which Windows does not have. To open it waits for somebody who writes to it.</summary>
internal static class Pipe
{
    public static async Task CreateAsync(string path, CancellationToken cancellationToken)
    {
        File.Delete(path);
        using var mkfifo = Process.Start("mkfifo", [path]);
        await mkfifo.WaitForExitAsync(cancellationToken);
        mkfifo.ExitCode.ShouldBe(0);
    }
}
