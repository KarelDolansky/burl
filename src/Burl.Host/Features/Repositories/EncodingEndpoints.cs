using Burl.Core.Content;
using Microsoft.Extensions.Options;

namespace Burl.Host.Features.Repositories;

internal static class EncodingEndpoints
{
    public static IEndpointRouteBuilder MapEncodingEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/encodings", (IOptions<ContentOptions> options) =>
                EncodingCatalog.Choices(TextDecoding.ResolveFallback(options.Value.FallbackEncoding)))
            .WithTags("Content")
            .WithName("GetEncodings")
            .WithDescription("The encodings a file can be decoded with; the file endpoint accepts their names.");

        return app;
    }
}
