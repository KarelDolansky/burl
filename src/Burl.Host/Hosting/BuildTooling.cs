using System.Reflection;

namespace Burl.Host.Hosting;

internal static class BuildTooling
{
    /// <summary>
    /// True while <c>Microsoft.Extensions.ApiDescription.Server</c> runs the app at build time to write the OpenAPI
    /// document: the entry assembly is then <c>GetDocument.Insider</c> (documented ASP.NET Core behaviour).
    /// </summary>
    public static bool IsOpenApiDocumentGeneration =>
        string.Equals(Assembly.GetEntryAssembly()?.GetName().Name, "GetDocument.Insider", StringComparison.Ordinal);
}
