using System.ComponentModel.DataAnnotations;

namespace Burl.Core.Git;

public sealed class GitOptions
{
    public const string SectionName = "Burl:Git";

    /// <summary>The git executable: a name looked up on PATH, or a full path.</summary>
    [Required]
    public string ExecutablePath { get; set; } = "git";

    /// <summary>Time limit of one invocation unless the request sets its own.</summary>
    [Range(typeof(TimeSpan), "00:00:01", "01:00:00")]
    public TimeSpan DefaultTimeout { get; set; } = TimeSpan.FromSeconds(60);
}
