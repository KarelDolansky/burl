using Burl.Host.Frontend;
using Microsoft.Extensions.Options;

namespace Burl.Host.Security;

/// <summary>
/// DNS-rebinding and cross-origin protection: the <c>Host</c> header must be exactly <c>127.0.0.1:&lt;port&gt;</c>
/// (400 otherwise), and a browser <c>Origin</c> header must be the app itself or the development server (403 otherwise).
/// Another site on 127.0.0.1 counts as same-site for cookies, so SameSite alone does not stop it.
/// </summary>
internal sealed partial class RequestOriginMiddleware(
    RequestDelegate next,
    ILocalEndpoint endpoint,
    IOptions<FrontendOptions> frontend,
    ILogger<RequestOriginMiddleware> logger)
{
    public Task InvokeAsync(HttpContext context)
    {
        var host = context.Request.Host.Value;
        if (!string.Equals(host, endpoint.Authority, StringComparison.OrdinalIgnoreCase))
        {
            LogRejectedHost(logger, host ?? string.Empty);
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return Task.CompletedTask;
        }

        var origin = context.Request.Headers.Origin.FirstOrDefault();
        if (origin is not null && !IsAllowedOrigin(origin))
        {
            LogRejectedOrigin(logger, origin);
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        }

        return next(context);
    }

    private bool IsAllowedOrigin(string origin) =>
        SameOrigin(origin, endpoint.Origin) || (frontend.Value.DevServerUrl is { } dev && SameOrigin(origin, dev));

    private static bool SameOrigin(string origin, Uri allowed) =>
        Uri.TryCreate(origin, UriKind.Absolute, out var uri)
        && Uri.Compare(uri, allowed, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0;

    [LoggerMessage(Level = LogLevel.Warning, Message = "Rejected request with Host header '{Host}'")]
    private static partial void LogRejectedHost(ILogger logger, string host);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Rejected request with Origin header '{Origin}'")]
    private static partial void LogRejectedOrigin(ILogger logger, string origin);
}
