using Microsoft.Extensions.FileProviders;

namespace Burl.Host.Frontend;

/// <summary>The production frontend, embedded in the executable at build time (only when it was built).</summary>
internal static class EmbeddedFrontend
{
    private const string Root = "wwwroot";
    private const string ManifestResourceName = "Microsoft.Extensions.FileProviders.Embedded.Manifest.xml";

    /// <summary>The embedded files, or <c>null</c> when the build did not include the frontend.</summary>
    public static IFileProvider? TryOpen()
    {
        var assembly = typeof(EmbeddedFrontend).Assembly;
        return assembly.GetManifestResourceNames().Contains(ManifestResourceName, StringComparer.Ordinal)
            ? new ManifestEmbeddedFileProvider(assembly, Root)
            : null;
    }
}
