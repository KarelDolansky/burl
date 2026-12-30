using Microsoft.Extensions.Options;

namespace Burl.Host.Features.Updates;

/// <summary>Where and how often an installed Burl looks for a newer release.</summary>
internal sealed class UpdateOptions
{
    public const string SectionName = "Burl:Updates";

    /// <summary>The public GitHub repository whose releases carry the Velopack packages.</summary>
    public Uri RepositoryUrl { get; set; } = new("https://github.com/KarelDolansky/burl");

    /// <summary>Time between background checks; the first runs at startup.</summary>
    public TimeSpan CheckInterval { get; set; } = TimeSpan.FromHours(6);

    /// <summary>How long a check waits for an answer; the user may be watching it.</summary>
    public TimeSpan CheckTimeout { get; set; } = TimeSpan.FromSeconds(30);
}

internal sealed class UpdateOptionsValidator : IValidateOptions<UpdateOptions>
{
    public ValidateOptionsResult Validate(string? name, UpdateOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (!options.RepositoryUrl.IsAbsoluteUri || options.RepositoryUrl.Scheme != Uri.UriSchemeHttps)
        {
            return ValidateOptionsResult.Fail($"{UpdateOptions.SectionName}:RepositoryUrl must be an absolute https:// URL, got '{options.RepositoryUrl}'.");
        }

        if (options.CheckTimeout <= TimeSpan.Zero || options.CheckTimeout > TimeSpan.FromHours(1))
        {
            return ValidateOptionsResult.Fail($"{UpdateOptions.SectionName}:CheckTimeout must be positive and at most one hour, got {options.CheckTimeout}.");
        }

        return options.CheckInterval < TimeSpan.FromMinutes(1)
            ? ValidateOptionsResult.Fail($"{UpdateOptions.SectionName}:CheckInterval must be at least one minute, got {options.CheckInterval}.")
            : ValidateOptionsResult.Success;
    }
}
