using Burl.Core.Git;
using Burl.Core.Parsing;
using Burl.Core.Repositories;
using Burl.Core.Storage;

namespace Burl.Core.Writing;

/// <summary>
/// Makes git wait until what it wrote is on the disk. By default it does so only for packs (on Windows for all objects):
/// after a power cut a branch may then name a commit whose file is empty, and git cannot read the repository any more.
/// </summary>
/// <param name="Settings">Settings of a write.</param>
/// <param name="SettingsForMany">Settings of a write that adds many objects and no ref to them.</param>
/// <param name="FlushesAfterMany">After a write with <paramref name="SettingsForMany"/> the file system has to be flushed.</param>
internal sealed record Durability(
    IReadOnlyList<KeyValuePair<string, string>> Settings,
    IReadOnlyList<KeyValuePair<string, string>> SettingsForMany,
    bool FlushesAfterMany)
{
    private static readonly KeyValuePair<string, string> Everything = new("core.fsync", "all");

    /// <summary>For <c>hash-object</c>, which knows no other way to write its objects than one by one.</summary>
    private static readonly KeyValuePair<string, string> Nothing = new("core.fsync", "none");

    /// <summary>
    /// On Linux it only starts the writing, which not every file system ends with the flush of another file, so the file
    /// system is flushed after it.
    /// </summary>
    private static readonly KeyValuePair<string, string> Together = new("core.fsyncMethod", "batch");

    /// <summary>The user's own choice.</summary>
    public static Durability AsConfigured { get; } = new([], [], FlushesAfterMany: false);

    /// <param name="config">The effective configuration.</param>
    /// <param name="capabilities">What the version of git can.</param>
    /// <param name="flushesAsAWhole">The file system of the objects can be flushed as a whole (<see cref="DiskFlush.CanFlushAsAWhole"/>).</param>
    public static Durability Of(IReadOnlyList<ConfigEntry> config, GitCapabilities capabilities, bool flushesAsAWhole)
    {
        if (config.Any(entry => entry.Key == "core.fsyncmethod" || (entry.Key == "core.fsyncobjectfiles" && !RepositoryConfig.IsTrue(entry.Value)))
            || (config.LastOrDefault(entry => entry.Key == Everything.Key) is { } chosen && chosen.Value != Everything.Value))
        {
            return AsConfigured;
        }

        if (!capabilities.Fsync)
        {
            KeyValuePair<string, string>[] objects = [new("core.fsyncObjectFiles", "true")];
            return new Durability(objects, flushesAsAWhole ? [] : objects, flushesAsAWhole);
        }

        return new Durability([Everything], flushesAsAWhole ? [Everything, Together] : [Everything], flushesAsAWhole);
    }

    /// <summary>The files that no setting is for are flushed after each command (<see cref="StateFiles"/>).</summary>
    public bool FlushesStateFiles => Settings.Count > 0;

    /// <param name="command">git's subcommand.</param>
    /// <param name="writesMany">It writes many objects and no ref to them.</param>
    public IReadOnlyList<KeyValuePair<string, string>> SettingsOf(string command, bool writesMany) =>
        !writesMany ? Settings
        : command == "hash-object" && FlushesAfterMany && SettingsForMany.Count > 0 ? [Nothing]
        : SettingsForMany;

    /// <summary>Ends a write of many objects.</summary>
    /// <param name="objectsDirectory">The repository's directory with the objects.</param>
    /// <exception cref="IOException">The disk reported an error.</exception>
    public void FlushMany(string objectsDirectory)
    {
        if (FlushesAfterMany)
        {
            DiskFlush.FileSystemOf(objectsDirectory);
        }
    }
}
