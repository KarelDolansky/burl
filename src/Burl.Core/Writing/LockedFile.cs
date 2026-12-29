using Burl.Core.Storage;

namespace Burl.Core.Writing;

/// <summary>Replaces a file of a git directory as git does: under a lock file, which then takes its place.</summary>
internal static class LockedFile
{
    /// <param name="file">The file; it need not exist.</param>
    /// <param name="content">The new content.</param>
    /// <param name="ensureUnchanged">Looks at the file once nobody else can change it any more.</param>
    /// <param name="cancellationToken">Cancels the write before the file is replaced.</param>
    /// <param name="writtenAt">
    /// The time that the file gets, instead of now. git reads a file again that was written when its index was, or later, so an
    /// index must not look newer than what it says.
    /// </param>
    /// <exception cref="RepositoryLockedException">Another program changes the file now, or ended while it did.</exception>
    public static async Task ReplaceAsync(string file, ReadOnlyMemory<byte> content, Action ensureUnchanged, CancellationToken cancellationToken, DateTime? writtenAt = null)
    {
        var temporary = file + ".lock";
        FileStream stream;
        try
        {
            stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        }
        catch (IOException) when (File.Exists(temporary))
        {
            throw new RepositoryLockedException(
                $"Another git process may be changing the repository: '{temporary}' exists. Nothing was changed. Try again when that process has finished; if none runs, one has crashed, and you can delete the file.");
        }

        try
        {
            await using (stream)
            {
                await stream.WriteAsync(content, cancellationToken);
                stream.Flush(flushToDisk: true);
            }

            if (writtenAt is { } time)
            {
                File.SetLastWriteTimeUtc(temporary, time);
            }

            ensureUnchanged();
            if (!OperatingSystem.IsWindows() && File.Exists(file))
            {
                File.SetUnixFileMode(temporary, File.GetUnixFileMode(file));
            }

            await FileReplacement.RunAsync(() => File.Move(temporary, file, overwrite: true), cancellationToken);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }

        await DiskFlush.FilesAsync([file], CancellationToken.None);
    }
}
