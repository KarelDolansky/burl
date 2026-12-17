using System.Text;
using Burl.Core.Content;

namespace Burl.Core.Tests.Content;

public sealed class EncodingCatalogTests
{
    private static readonly Encoding Windows1252 = TextDecoding.ResolveFallback("windows-1252");

    [Fact]
    public void Every_choice_is_accepted_by_name_and_reported_under_the_same_name()
    {
        foreach (var choice in EncodingCatalog.Choices(Windows1252))
        {
            TextDecoding.GetEncoding(choice.Name).WebName.ShouldBe(choice.Name);
        }
    }

    [Fact]
    public void Unicode_encodings_come_first()
    {
        EncodingCatalog.Choices(Windows1252).Take(3).Select(choice => choice.Name).ShouldBe(["utf-8", "utf-16", "utf-16BE"]);
    }

    [Fact]
    public void The_fallback_is_marked()
    {
        EncodingCatalog.Choices(Windows1252).Where(choice => choice.IsFallback).Select(choice => choice.Name).ShouldBe(["windows-1252"]);
    }

    [Fact]
    public void A_fallback_outside_the_list_is_added()
    {
        var choices = EncodingCatalog.Choices(TextDecoding.ResolveFallback("ibm437"));

        choices[^1].ShouldBe(new EncodingChoice("ibm437", TextDecoding.GetEncoding("ibm437").EncodingName, IsFallback: true));
    }

    [Fact]
    public void The_names_are_unique()
    {
        var names = EncodingCatalog.Choices(Windows1252).Select(choice => choice.Name).ToList();

        names.ShouldBeUnique();
    }
}
