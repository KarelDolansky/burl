using Burl.Core.Storage;

namespace Burl.Core.Writing;

/// <summary>Replaces a file of git as git does: under a lock file, which then takes its place.</summary>
internal static class LockedFile
{
    /// <summary>EEXIST. The lock can be gone again before anybody looks for it.</summary>
    private const int ErrorExists = 17;

    /// <summary>ERROR_FILE_EXISTS as an HRESULT.</summary>
    private const int WindowsErrorExists = unchecked((int)0x80070050);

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
        var (stream, temporary) = Lock(file);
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

    /// <summary>Deletes a file that nobody else is changing.</summary>
    /// <param name="file">An existing file.</param>
    /// <param name="ensureUnchanged">Looks at the file once nobody else can change it any more.</param>
    /// <param name="cancellationToken">Cancels it before the file is deleted.</param>
    /// <exception cref="RepositoryLockedException">Another program changes the file now, or ended while it did.</exception>
    public static async Task DeleteAsync(string file, Action ensureUnchanged, CancellationToken cancellationToken)
    {
        var (stream, temporary) = Lock(file);
        try
        {
            await stream.DisposeAsync();
            ensureUnchanged();
            await FileReplacement.RunAsync(() => File.Delete(file), cancellationToken);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static (FileStream Stream, string File) Lock(string file)
    {
        var temporary = file + ".lock";
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows() && File.Exists(file))
        {
            // What only the user may read must not be open to others while it is written.
            options.UnixCreateMode = File.GetUnixFileMode(file);
        }

        try
        {
            return (new FileStream(temporary, options), temporary);
        }
        catch (IOException exception) when (File.Exists(temporary) || exception.HResult is ErrorExists or WindowsErrorExists)
        {
            throw new RepositoryLockedException(
                $"Another git process may be changing '{file}': '{temporary}' exists. Nothing was changed. Try again when that process has finished; if none runs, one has crashed, and you can delete the file.");
        }
    }
}
