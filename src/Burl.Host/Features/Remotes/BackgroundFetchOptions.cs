using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace Burl.Host.Features.Remotes;

/// <summary>How often the open repositories are fetched while the user has turned background fetching on.</summary>
internal sealed class BackgroundFetchOptions
{
    public const string SectionName = "Burl:BackgroundFetch";

    /// <summary>Time between two fetches of a repository.</summary>
    [Range(typeof(TimeSpan), "00:01:00", "1.00:00:00")]
    public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>How often Burl looks for a repository that is due, also one opened since.</summary>
    [Range(typeof(TimeSpan), "00:00:01", "01:00:00")]
    public TimeSpan CheckInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Time limit of one fetch.</summary>
    [Range(typeof(TimeSpan), "00:00:01", "01:00:00")]
    public TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(5);
}

[OptionsValidator]
internal sealed partial class BackgroundFetchOptionsValidator : IValidateOptions<BackgroundFetchOptions>;
