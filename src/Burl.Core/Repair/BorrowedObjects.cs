using Burl.Core.Parsing;
using Burl.Core.Repositories;
using Burl.Core.Writing;

namespace Burl.Core.Repair;

/// <summary>
/// The directories of other repositories whose objects a repository uses too (<c>objects/info/alternates</c>, as after
/// <c>git clone --shared</c>). git stores nothing that one of them has, also when it is damaged there.
/// </summary>
internal sealed class BorrowedObjects
{
    /// <summary>git goes no further from one repository to the next either.</summary>
    private const int MaxDepth = 5;

    private readonly List<string> _directories = [];

    /// <param name="commonDirectory">The common directory of the repository.</param>
    public BorrowedObjects(string commonDirectory)
    {
        Add(Path.Combine(commonDirectory, LooseObjects.DirectoryName), depth: 0);
    }

    /// <summary>Whether one of them has a whole file of an object, and git reads no damaged one before.</summary>
    public bool HasWhole(string id) => _directories.Select(directory => LooseObjects.IsWholeIn(directory, id)).FirstOrDefault(isWhole => isWhole is not null) == true;

    /// <summary>The first of them, if the file of an object is damaged in it.</summary>
    public string? DirectoryWithDamaged(string id) =>
        _directories.FirstOrDefault(directory => LooseObjects.IsWholeIn(directory, id) is not null) is { } first && LooseObjects.IsWholeIn(first, id) == false ? first : null;

    /// <summary>Those of some objects whose files are damaged there, with the bytes on the disk of these files.</summary>
    public Task<List<(string Id, long Length)>> FindDamagedAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken) => _directories.Count == 0
        ? Task.FromResult(new List<(string Id, long Length)>())
        : Task.Run(
            () => ids.AsParallel().WithCancellation(cancellationToken)
                .Select(id => (Id: id, Directory: DirectoryWithDamaged(id)))
                .Where(found => found.Directory is not null)
                .Select(found => (found.Id, LooseObjects.LengthIn(found.Directory!, found.Id)))
                .ToList(),
            cancellationToken);

    private void Add(string directory, int depth)
    {
        if (depth >= MaxDepth)
        {
            return;
        }

        foreach (var line in (GitFolder.Read(directory, "info", "alternates") ?? string.Empty).Split('\n').Select(line => line.TrimEnd('\r', '\0')))
        {
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            var other = Path.GetFullPath(QuotedPath.Unquote(line), directory);
            if (!_directories.Contains(other, StringComparer.Ordinal))
            {
                _directories.Add(other);
                Add(other, depth + 1);
            }
        }
    }
}
