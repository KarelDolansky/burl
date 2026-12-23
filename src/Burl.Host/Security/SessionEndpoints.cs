using Burl.Host.Cli;

namespace Burl.Host.Security;

internal static class SessionEndpoints
{
    public const string AuthPath = "/auth";
    public const string TokenQueryKey = "token";

    /// <summary>
    /// Token exchange: the window opens <c>/auth?token=…</c>; a valid token becomes an HttpOnly session cookie
    /// and the browser is redirected to the app, so the token does not stay in the address.
    /// </summary>
    public static IEndpointRouteBuilder MapSessionEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(AuthPath, (HttpContext context, SessionToken token, SessionCookie cookie, LaunchOptions options) =>
            {
                var presented = context.Request.Query[TokenQueryKey].FirstOrDefault();
                if (!token.Matches(presented))
                {
                    return Results.Unauthorized();
                }

                context.Response.Cookies.Append(cookie.Name, token.Value, cookie.Options);
                return Results.Redirect(options.Difftool is null ? "/" : "/difftool");
            })
            .AllowAnonymous()
            .ExcludeFromDescription();

        return app;
    }
}
