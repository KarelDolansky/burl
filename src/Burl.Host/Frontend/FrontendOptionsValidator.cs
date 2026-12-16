using Microsoft.Extensions.Options;

namespace Burl.Host.Frontend;

internal sealed class FrontendOptionsValidator : IValidateOptions<FrontendOptions>
{
    public ValidateOptionsResult Validate(string? name, FrontendOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (options.DevServerUrl is not { } url)
        {
            return ValidateOptionsResult.Success;
        }

        if (!url.IsAbsoluteUri || url.Scheme != Uri.UriSchemeHttp || !url.IsLoopback)
        {
            return ValidateOptionsResult.Fail(
                $"{FrontendOptions.SectionName}:DevServerUrl must be an absolute http:// loopback URL, got '{url}'.");
        }

        return ValidateOptionsResult.Success;
    }
}
