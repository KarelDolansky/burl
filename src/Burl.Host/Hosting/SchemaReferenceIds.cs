using System.Collections.Concurrent;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.OpenApi;

namespace Burl.Host.Hosting;

/// <summary>
/// Reference ids of the OpenAPI schemas: the default (the type name), refusing two types with one name, which would
/// otherwise share a schema and give the generated client the wrong type for one of them.
/// </summary>
internal sealed class SchemaReferenceIds
{
    private readonly ConcurrentDictionary<string, Type> _types = new(StringComparer.Ordinal);

    /// <exception cref="InvalidOperationException">Another type already has this reference id.</exception>
    public string? Create(JsonTypeInfo typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        var id = OpenApiOptions.CreateDefaultSchemaReferenceId(typeInfo);
        if (id is null)
        {
            return null;
        }

        var type = Nullable.GetUnderlyingType(typeInfo.Type) ?? typeInfo.Type;
        var registered = _types.GetOrAdd(id, type);
        return registered == type
            ? id
            : throw new InvalidOperationException($"{registered.FullName} and {type.FullName} would share the OpenAPI schema '{id}'; rename one of them.");
    }
}
