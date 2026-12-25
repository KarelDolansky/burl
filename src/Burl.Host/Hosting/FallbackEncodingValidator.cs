using Burl.Core.Content;
using Microsoft.Extensions.Options;

namespace Burl.Host.Hosting;

/// <summary>A configured fallback encoding must exist, so a typo fails at start-up instead of on the first file.</summary>
internal sealed class FallbackEncodingValidator : IValidateOptions<ContentOptions>
{
    public ValidateOptionsResult Validate(string? name, ContentOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        try
        {
            TextDecoding.ResolveFallback(options.FallbackEncoding);
            return ValidateOptionsResult.Success;
        }
        catch (ArgumentException)
        {
            return ValidateOptionsResult.Fail($"{ContentOptions.SectionName}:FallbackEncoding '{options.FallbackEncoding}' is not a known encoding.");
        }
    }
}
