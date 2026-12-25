using System.Security.Cryptography;
using System.Text;

namespace Burl.Testing;

/// <summary>Files as Git LFS leaves them in a repository: a pointer in git, the content in the store. git-lfs is not needed.</summary>
public static class LfsFile
{
    public static string PointerTo(string content) =>
        $"version https://git-lfs.github.com/spec/v1\noid sha256:{Oid(content)}\nsize {Encoding.UTF8.GetByteCount(content)}\n";

    /// <summary>Commits the pointer to <paramref name="content"/>.</summary>
    /// <param name="repository">The repository.</param>
    /// <param name="path">The file.</param>
    /// <param name="content">What the file stands for.</param>
    /// <param name="store">Whether the content is in the local store, as after a download.</param>
    public static string CommitLfsFile(this TestRepository repository, string path, string content, bool store = true)
    {
        ArgumentNullException.ThrowIfNull(repository);
        if (store)
        {
            var oid = Oid(content);
            repository.WriteFile($".git/lfs/objects/{oid[..2]}/{oid[2..4]}/{oid}", content);
        }

        return repository.WriteFile(path, PointerTo(content)).Commit($"Change {path}");
    }

    private static string Oid(string content) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
}
