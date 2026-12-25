using System.Text.Json.Nodes;
using Burl.Core.Storage;

namespace Burl.Core.Tests.Storage;

public sealed class JsonValuesTests
{
    [Fact]
    public void RemoveNullElements_NamesTheElementsAsTheyAreInTheDocument()
    {
        var root = JsonNode.Parse("""{ "a": [null, { "b": [1, null, 2, null] }, null, { "b": [null] }] }""")!;

        var removed = JsonValues.RemoveNullElements(root);

        removed.ShouldBe(["$.a[0]", "$.a[2]", "$.a[1].b[1]", "$.a[1].b[3]", "$.a[3].b[0]"]);
        root.ToJsonString().ShouldBe("""{"a":[{"b":[1,2]},{"b":[]}]}""");
    }
}
