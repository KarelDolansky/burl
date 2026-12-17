namespace Burl.Testing;

public static class TestDirectory
{
    /// <summary>Deletes a directory tree that git wrote into; a missing directory is fine.</summary>
    public static void Delete(string path)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        // git writes objects read-only; Windows refuses to delete read-only files.
        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(path, recursive: true);
    }
}
