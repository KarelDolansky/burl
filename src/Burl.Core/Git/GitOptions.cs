using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace Burl.Core.Git;

public sealed class GitOptions
{
    public const string SectionName = "Burl:Git";

    public const string DefaultExecutable = "git";

    /// <summary>
    /// The git executable: a name looked up on PATH, or a full path. For the default name, the installation directories of
    /// Git for Windows count too.
    /// </summary>
    [Required]
    public string ExecutablePath { get; set; } = DefaultExecutable;

    /// <summary>Time limit of one read unless the request sets its own.</summary>
    [Range(typeof(TimeSpan), "00:00:01", "01:00:00")]
    public TimeSpan DefaultTimeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// How long a local write may do nothing unless the request sets its own limit. While git, a hook or a filter works,
    /// it has none: a filter that downloads large files can take hours, and a stopped write leaves half of the files changed.
    /// </summary>
    [Range(typeof(TimeSpan), "00:00:01", "1.00:00:00")]
    public TimeSpan HookTimeout { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>Longest wait for another git process that uses the index before a local write starts and may fail at its lock.</summary>
    [Range(typeof(TimeSpan), "00:00:00", "00:01:00")]
    public TimeSpan IndexLockWait { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long nobody else may have written the index before a local write starts: a command of a terminal may be between
    /// two of its steps.
    /// </summary>
    [Range(typeof(TimeSpan), "00:00:00", "00:00:10")]
    public TimeSpan IndexQuietTime { get; set; } = TimeSpan.FromMilliseconds(250);

    /// <summary>Longest wait for the writes of this application before a change of the settings for all repositories is refused.</summary>
    [Range(typeof(TimeSpan), "00:00:00", "00:01:00")]
    public TimeSpan RunningWritesWait { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Refuse a write that does not fit on the disk. Turn it off for a file system that tells a wrong amount of free space.
    /// </summary>
    public bool CheckFreeSpace { get; set; } = true;

    /// <summary>
    /// How long a clone, fetch, pull or push may do nothing and report no progress. The whole transfer has no limit: a
    /// large repository can take hours on a slow line.
    /// </summary>
    [Range(typeof(TimeSpan), "00:00:01", "1.00:00:00")]
    public TimeSpan NetworkTimeout { get; set; } = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Longest wait for the drive of a repository to say whether its files changed, or whether it is there at all. A disk
    /// that sleeps needs seconds to start; a network drive without a connection may not answer for minutes.
    /// </summary>
    [Range(typeof(TimeSpan), "00:00:01", "01:00:00")]
    public TimeSpan DriveTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>How long a <c>git cat-file</c> process of a local repository waits for the next object before it ends.</summary>
    [Range(typeof(TimeSpan), "00:00:01", "01:00:00")]
    public TimeSpan ObjectReaderIdleLimit { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>Memory for blob contents shared by all open repositories (LRU, keyed by object id).</summary>
    [Range(0, long.MaxValue)]
    public long ObjectCacheBytes { get; set; } = 64L * 1024 * 1024;

    /// <summary>Largest object read into memory; bigger objects are reported, not read.</summary>
    [Range(1, int.MaxValue)]
    public int MaxObjectBytes { get; set; } = 256 * 1024 * 1024;
}

[OptionsValidator]
public sealed partial class GitOptionsValidator : IValidateOptions<GitOptions>;
