using System.Text;
using Burl.Core.Git;
using Burl.Core.Parsing;

namespace Burl.Core.Repositories;

/// <summary>
/// Finds a repository whose config a power failure left empty: git writes it without waiting for the disk, for example when a
/// branch gets its upstream. With an empty one git goes on without the settings, and without a local filter, for example,
/// it stores files as they are. With zeros in it git does nothing at all.
/// </summary>
internal static class DamagedConfigFile
{
    private const string FileName = "config";

    private const string Pack = "pack-";

    /// <summary>The length of an id with SHA-256.</summary>
    private const int IdLength = 64;

    /// <summary>The digits of an id that are the directory of a loose object, not its name.</summary>
    private const int DirectoryDigits = 2;

    /// <summary>Lets an empty one pass: reading goes on, and nothing is written before the other check.</summary>
    /// <exception cref="ConfigDamagedException">git cannot read the config, because it has only zeros.</exception>
    public static void EnsureReadable(GitFolder folder, GitVersion version)
    {
        ArgumentNullException.ThrowIfNull(folder);
        if (folder.HasObjectsAndRefs && GitFolder.Read(folder.CommonDirectory, FileName) is { Length: > 0 } content && GitFolder.IsBlank(content))
        {
            throw Describe(folder.CommonDirectory, folder.GitDirectory == folder.CommonDirectory ? folder.Path : null, version);
        }
    }

    /// <summary>git always writes some settings when it creates a repository. A repository on a server is only read there.</summary>
    /// <exception cref="ConfigDamagedException">The config is there and empty.</exception>
    public static void EnsureNone(RepositoryContext repository)
    {
        ArgumentNullException.ThrowIfNull(repository);
        if (!repository.IsRemote
            && File.Exists(Path.Combine(repository.CommonDirectory, FileName))
            && GitFolder.Read(repository.CommonDirectory, FileName) is { } content
            && GitFolder.IsBlank(content))
        {
            throw Describe(repository.CommonDirectory, repository.GitDirectory == repository.CommonDirectory ? repository.WorkingTree : null, repository.Capabilities.Version);
        }
    }

    /// <param name="directory">The git directory that has the config.</param>
    /// <param name="workingTree">The folder of its files, if known. Without a config git finds it only from there.</param>
    /// <param name="version">The version of git, which knows only its own formats.</param>
    private static ConfigDamagedException Describe(string directory, string? workingTree, GitVersion version)
    {
        var folder = workingTree ?? (Path.GetFileName(directory) == ".git" ? Path.GetDirectoryName(directory) : null);
        var command = $"git init --object-format={(HasLongIds(directory) ? "sha256" : "sha1")}";
        if (version >= new GitVersion(2, 45, 0))
        {
            command += $" --ref-format={(Directory.Exists(Path.Combine(directory, "reftable")) ? "reftable" : "files")}";
        }

        // git looks for that only when it creates a repository, not when it makes the config again.
        var ignoresCase = File.Exists(Path.Combine(directory, "CoNfIg"));
        return new ConfigDamagedException(
            Path.Combine(directory, FileName),
            folder ?? directory,
            [
                folder is null ? command + " --bare" : command,
                .. ignoresCase ? ["git config core.ignorecase true"] : Array.Empty<string>(),
                .. RemotesIn(directory).Where(ShellWord.IsPlain).Select(remote => $"git remote add {remote} <address>"),
            ]);
    }

    /// <summary>Whether the ids are those of SHA-256, by the reflog, or by the names of the objects and packs.</summary>
    private static bool HasLongIds(string directory)
    {
        if (ReflogParser.IdsInFile(Encoding.UTF8.GetBytes(GitFolder.Read(directory, "logs", "HEAD") ?? string.Empty)).FirstOrDefault() is { } id)
        {
            return id.Length == IdLength;
        }

        var objects = Path.Combine(directory, "objects");
        return Directory.Exists(objects)
            && Directory.EnumerateFiles(objects, "*", SearchOption.AllDirectories)
                .Select(file => Path.GetFileNameWithoutExtension(file))
                .Any(name => name.Length == IdLength - DirectoryDigits || (name.StartsWith(Pack, StringComparison.Ordinal) && name.Length == Pack.Length + IdLength));
    }

    private static IEnumerable<string> RemotesIn(string directory) =>
        new[] { Path.Combine(directory, "refs", "remotes"), Path.Combine(directory, "logs", "refs", "remotes") }
            .Where(Directory.Exists)
            .SelectMany(Directory.EnumerateDirectories)
            .Select(remote => Path.GetFileName(remote))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);
}

/// <summary>The settings of the repository got lost with its config. Nothing is written until it has some again.</summary>
/// <param name="file">The config.</param>
/// <param name="folder">Where the commands have to run.</param>
/// <param name="commands">What makes the settings again that git needs.</param>
public sealed class ConfigDamagedException(string file, string folder, IReadOnlyList<string> commands)
    : Exception(
        $"The file '{file}' with the settings of the repository is empty or damaged, as after a power failure. Without them git could store files in another form, so Burl changes nothing until it is repaired. Your files and commits are as they were. "
        + $"To go on, delete the file and run the commands below in the folder '{folder}': git makes the settings again that it needs, and changes nothing else. Others, such as the upstreams of branches and filters, are yours to make again.")
{
    public string File => file;

    public string Folder => folder;

    public IReadOnlyList<string> Commands => commands;
}
