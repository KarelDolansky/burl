namespace Burl.Core.Storage;

/// <summary>Changes files that may have the read-only attribute of Windows, which stops their owner too.</summary>
internal static class ReadOnlyFile
{
    /// <summary>Runs <paramref name="change"/> without the attribute, which the file has again afterwards.</summary>
    /// <param name="file">An existing file, no link.</param>
    /// <param name="change">What to do with the file. Elsewhere than on Windows it runs as it is.</param>
    public static void Change(string file, Action change)
    {
        if (!OperatingSystem.IsWindows())
        {
            change();
            return;
        }

        var attributes = File.GetAttributes(file);
        if (!attributes.HasFlag(FileAttributes.ReadOnly))
        {
            change();
            return;
        }

        File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
        try
        {
            change();
        }
        finally
        {
            File.SetAttributes(file, attributes);
        }
    }
}
