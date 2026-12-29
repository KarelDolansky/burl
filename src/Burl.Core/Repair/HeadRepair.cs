using System.Text;
using Burl.Core.Branches;
using Burl.Core.Repositories;
using Burl.Core.Writing;

namespace Burl.Core.Repair;

/// <summary>
/// Writes a HEAD that a power failure left empty. git does not take the folder for a repository then, so it cannot do that
/// itself. No program of the repository runs, so it needs no trust.
/// </summary>
public sealed class HeadRepair(RepairStore store)
{
    /// <summary>Writes the file again. A mistake can be undone (<see cref="RepairService.UndoAsync"/>).</summary>
    /// <param name="path">A folder of the repository.</param>
    /// <param name="branch">One of <see cref="HeadChoices.Branches"/>, or any name when there are none.</param>
    /// <param name="commit"><see cref="HeadChoices.Commit"/> instead of a branch.</param>
    /// <param name="cancellationToken">Cancels it before the file is written.</param>
    /// <returns>The id of the repair.</returns>
    /// <exception cref="ArgumentException">git would not accept the name for a branch.</exception>
    /// <exception cref="RepairOutdatedException">HEAD is not damaged any more, or it is none of the choices.</exception>
    /// <exception cref="RepositoryLockedException">Another program is writing HEAD.</exception>
    public async Task<string> RepairAsync(string path, string? branch, string? commit, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (branch is not null)
        {
            RefName.ValidateBranch(branch);
        }

        if (GitFolder.Find(Path.GetFullPath(path)) is not { HasObjectsAndRefs: true } folder
            || !DamagedHeadFile.IsIn(folder.GitDirectory)
            || DamagedHeadFile.LineOf(DamagedHeadFile.ChoicesOf(folder), branch, commit) is not { } line)
        {
            throw new RepairOutdatedException();
        }

        var head = Path.Combine(folder.GitDirectory, DamagedHeadFile.Name);
        var copies = await store.CreateAsync(RepositoryPath.WithoutLinks(Path.GetFullPath(folder.GitDirectory)), [(DamagedFileKind.Head, head)], cancellationToken);
        var content = Encoding.UTF8.GetBytes(line + "\n");
        await LockedFile.ReplaceAsync(head, content, EnsureIsDamaged, cancellationToken);
        await store.CompleteAsync(copies, DamagedFileKind.Head, content, CancellationToken.None);
        return copies.Id;

        void EnsureIsDamaged()
        {
            if (!DamagedHeadFile.IsIn(folder.GitDirectory))
            {
                throw new RepairOutdatedException();
            }
        }
    }
}
