namespace Burl.Host.Security;

/// <summary>
/// Headers of every response. The UI shows the content of repositories anybody can have written, and its page may ask for
/// every operation: the content security policy lets it run and load only what Burl itself serves, and no other page can
/// put it in a frame. <c>Cross-Origin-Resource-Policy</c> does the same for a page of another server on 127.0.0.1, which
/// counts as same-site and would get the session cookie sent.
/// </summary>
internal sealed class SecurityHeadersMiddleware(RequestDelegate next, IHostEnvironment environment)
{
    /// <summary>
    /// The editor adds its styles as <c>style</c> elements, and images in stylesheets are <c>data:</c> URLs.
    /// </summary>
    public const string ContentSecurityPolicy =
        "default-src 'none'; script-src 'self'; worker-src 'self'; connect-src 'self'; font-src 'self'; "
        + "style-src 'self' 'unsafe-inline'; img-src 'self' data:; "
        + "base-uri 'none'; form-action 'none'; frame-ancestors 'none'";

    public Task InvokeAsync(HttpContext context)
    {
        // Set last: the exception handler clears the headers of the response it replaces.
        context.Response.OnStarting(AddHeaders, context.Response.Headers);
        return next(context);
    }

    private Task AddHeaders(object state)
    {
        var headers = (IHeaderDictionary)state;
        headers.XContentTypeOptions = "nosniff";
        headers["Cross-Origin-Resource-Policy"] = "same-origin";
        if (!environment.IsDevelopment())
        {
            // The API reference of a development build needs inline scripts.
            headers.ContentSecurityPolicy = ContentSecurityPolicy;
        }

        return Task.CompletedTask;
    }
}
