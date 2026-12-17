using Burl.Host.Editor;

namespace Burl.Host.Tests.Editor;

public sealed class CommandTemplateTests
{
    [Fact]
    public void Parse_SplitsWordsAndKeepsQuotedWhitespaceAndBackslashes()
    {
        var template = CommandTemplate.Parse(@"""C:\Program Files\Editor\editor.exe"" --line {line}  '{file}'");

        template.Executable.ShouldBe(@"C:\Program Files\Editor\editor.exe");
        template.Arguments.ShouldBe(["--line", "{line}", "{file}"]);
        template.HasLine.ShouldBeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("editor \"{file}")]
    public void Parse_RejectsAnEmptyCommandOrAnUnterminatedQuote(string text) =>
        Should.Throw<FormatException>(() => CommandTemplate.Parse(text));

    [Fact]
    public void ExpandArguments_ReplacesThePlaceholdersInsideWords()
    {
        var template = CommandTemplate.Parse("code --goto {file}:{line}");

        template.ExpandArguments("/work/a b.txt", 12).ShouldBe(["--goto", "/work/a b.txt:12"]);
    }

    [Fact]
    public void ExpandCommand_InsertsTheWholeCommandLineForTheCommandWord()
    {
        var terminal = CommandTemplate.Parse("konsole -e {command}");

        terminal.ExpandCommand("/usr/bin/vim", ["+3", "/work/a.txt"]).ShouldBe(["-e", "/usr/bin/vim", "+3", "/work/a.txt"]);
    }
}
