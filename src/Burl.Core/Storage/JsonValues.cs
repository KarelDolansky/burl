using System.Globalization;
using System.Text.Json.Nodes;

namespace Burl.Core.Storage;

/// <summary>Removes single values from a JSON document.</summary>
internal static class JsonValues
{
    /// <summary>Removes the null elements of every list: the serializer accepts them also where the document has none.</summary>
    /// <returns>The JSON paths the elements had.</returns>
    public static IReadOnlyList<string> RemoveNullElements(JsonNode root)
    {
        var found = new List<(JsonArray Array, int Index, string Path)>();
        FindNullElements(root, found);
        foreach (var (array, index, _) in Enumerable.Reverse(found))
        {
            array.RemoveAt(index);
        }

        return [.. found.Select(element => element.Path)];
    }

    /// <summary>Removes the value at a JSON path as <see cref="System.Text.Json.JsonException.Path"/> reports it.</summary>
    /// <returns><see langword="false"/> when the path is the document itself or leads nowhere.</returns>
    public static bool Remove(JsonNode root, string path) =>
        path.StartsWith('$') && RemoveAt(root, path.AsSpan(1));

    private static void FindNullElements(JsonNode node, List<(JsonArray Array, int Index, string Path)> found)
    {
        if (node is JsonArray array)
        {
            for (var index = 0; index < array.Count; index++)
            {
                if (array[index] is null)
                {
                    found.Add((array, index, string.Create(CultureInfo.InvariantCulture, $"{array.GetPath()}[{index}]")));
                }
            }
        }

        var children = node switch
        {
            JsonArray elements => elements.ToList(),
            JsonObject properties => properties.Select(property => property.Value).ToList(),
            _ => [],
        };
        foreach (var child in children.OfType<JsonNode>())
        {
            FindNullElements(child, found);
        }
    }

    private static bool RemoveAt(JsonNode? node, ReadOnlySpan<char> path)
    {
        if (node is JsonArray array)
        {
            var end = path.IndexOf(']');
            if (end < 0 || path[0] != '[' || !int.TryParse(path[1..end], NumberStyles.None, CultureInfo.InvariantCulture, out var index) || index >= array.Count)
            {
                return false;
            }

            if (end + 1 < path.Length)
            {
                return RemoveAt(array[index], path[(end + 1)..]);
            }

            array.RemoveAt(index);
            return true;
        }

        if (node is not JsonObject properties)
        {
            return false;
        }

        // A name with special characters is quoted and not escaped, so only the names themselves tell where one ends.
        foreach (var name in properties.Select(property => property.Key).ToList())
        {
            foreach (var step in (string[])[$".{name}", $"['{name}']"])
            {
                if (path.SequenceEqual(step))
                {
                    return properties.Remove(name);
                }

                if (path.StartsWith(step, StringComparison.Ordinal) && path[step.Length] is '.' or '[' && RemoveAt(properties[name], path[step.Length..]))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
