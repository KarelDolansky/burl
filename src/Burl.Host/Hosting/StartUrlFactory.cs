using Burl.Host.Frontend;
using Burl.Host.Security;
using Microsoft.Extensions.Options;

namespace Burl.Host.Hosting;

/// <summary>Builds the URL the UI opens first: the token exchange endpoint, which sets the session cookie.</summary>
internal sealed class StartUrlFactory(ILocalEndpoint endpoint, SessionToken token, IOptions<FrontendOptions> frontend)
{
    public Uri Create()
    {
        var origin = frontend.Value.DevServerUrl ?? endpoint.Origin;
        return new Uri(origin, $"{SessionEndpoints.AuthPath}?{SessionEndpoints.TokenQueryKey}={token.Value}");
    }
}
