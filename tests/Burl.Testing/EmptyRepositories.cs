using System.Collections.Concurrent;

namespace Burl.Testing;

/// <summary>
/// Empty repositories, made by <c>git init</c> once per initial branch and then copied: starting git costs far more
/// than copying a few files, above all on Windows.
/// </summary>
internal static class EmptyRepositories
{
    private static readonly ConcurrentDictionary<string, Lazy<string>> ByInitialBranch = new(StringComparer.Ordinal);

    public static void CopyTo(string directory, string initialBranch) =>
        TestDirectory.Copy(ByInitialBranch.GetOrAdd(initialBranch, static branch => new Lazy<string>(() => Create(branch))).Value, directory);

    public static void Delete()
    {
        foreach (var branch in ByInitialBranch.Keys)
        {
            if (ByInitialBranch.TryRemove(branch, out var repository) && repository.IsValueCreated)
            {
                TestDirectory.Delete(repository.Value);
            }
        }
    }

    private static string Create(string initialBranch)
    {
        var directory = Directory.CreateTempSubdirectory("burl-empty-").FullName;
        GitCli.Expect(directory, null, "init", "--quiet", "--initial-branch", initialBranch);
        foreach (var sample in Directory.EnumerateFiles(Path.Combine(directory, ".git", "hooks"), "*.sample"))
        {
            File.Delete(sample);
        }

        return directory;
    }
}
