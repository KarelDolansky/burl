using Burl.Core.Content;

namespace Burl.Core.Tests.Content;

public sealed class LineEndingsTests
{
    [Theory]
    [InlineData("", LineEnding.Lf)]
    [InlineData("no break", LineEnding.Lf)]
    [InlineData("a\nb\n", LineEnding.Lf)]
    [InlineData("a\r\nb\r\n", LineEnding.CrLf)]
    [InlineData("a\rb\r", LineEnding.Cr)]
    [InlineData("a\r\nb\r\nc\n", LineEnding.CrLf)]
    [InlineData("a\r\nb\n", LineEnding.Lf)]
    [InlineData("a\rb\rc\r\nd\n", LineEnding.Cr)]
    public void Dominant_CountsEachStyle(string text, LineEnding expected) => LineEndings.Dominant(text).ShouldBe(expected);

    [Theory]
    [InlineData(LineEnding.Lf, "a\nb\nc\nd")]
    [InlineData(LineEnding.CrLf, "a\r\nb\r\nc\r\nd")]
    [InlineData(LineEnding.Cr, "a\rb\rc\rd")]
    public void Normalize_RewritesEveryLineBreak(LineEnding ending, string expected) =>
        LineEndings.Normalize("a\r\nb\rc\nd", ending).ShouldBe(expected);

    [Fact]
    public void Normalize_KeepsOtherSeparators() =>
        LineEndings.Normalize("a\u0085b\u2028c\u2029d\fe\r\n", LineEnding.CrLf).ShouldBe("a\u0085b\u2028c\u2029d\fe\r\n");
}
