using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Burl.Host.Hosting;

namespace Burl.Host.Tests.Hosting;

public sealed class SchemaReferenceIdsTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };

    [Fact]
    public void A_type_keeps_its_name_also_when_nullable()
    {
        var ids = new SchemaReferenceIds();

        ids.Create(Json.GetTypeInfo<First.Sample>()).ShouldBe("Sample");
        ids.Create(Json.GetTypeInfo<First.Sample>()).ShouldBe("Sample");
        ids.Create(Json.GetTypeInfo<First.Kind?>()).ShouldBe("Kind");
        ids.Create(Json.GetTypeInfo<First.Kind>()).ShouldBe("Kind");
    }

    [Fact]
    public void Two_types_with_one_name_are_refused()
    {
        var ids = new SchemaReferenceIds();
        ids.Create(Json.GetTypeInfo<First.Sample>());

        Should.Throw<InvalidOperationException>(() => ids.Create(Json.GetTypeInfo<Second.Sample>()))
            .Message.ShouldContain("'Sample'");
    }

    private static class First
    {
        public enum Kind
        {
            One,
        }

        public sealed record Sample(string Name);
    }

    private static class Second
    {
        public sealed record Sample(int Count);
    }
}
