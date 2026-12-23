using Burl.Core.Branches;
using Burl.Testing;

namespace Burl.Core.Tests.Branches;

public sealed class RefNameTests
{
    [Theory]
    [InlineData("topic")]
    [InlineData("feature/login-form")]
    [InlineData("fix_1.2")]
    [InlineData("naïve")]
    [InlineData("a@b")]
    [InlineData("")]
    [InlineData("-topic")]
    [InlineData("a@{1}")]
    [InlineData("a..b")]
    [InlineData("a b")]
    [InlineData("a~1")]
    [InlineData("a^")]
    [InlineData("a:b")]
    [InlineData("a?")]
    [InlineData("a*")]
    [InlineData("a[b")]
    [InlineData("a\\b")]
    [InlineData("a\tb")]
    [InlineData("topic/")]
    [InlineData("/topic")]
    [InlineData("topic.")]
    [InlineData("a//b")]
    [InlineData(".hidden")]
    [InlineData("a/.hidden")]
    [InlineData("topic.lock")]
    [InlineData("a.lock/b")]
    [InlineData("HEAD")]
    public void Validate_AgreesWithGit(string name)
    {
        var gitAccepts = GitCli.Run(Path.GetTempPath(), null, "check-ref-format", "--branch", name).ExitCode == 0;

        if (gitAccepts)
        {
            RefName.ValidateBranch(name).ShouldBe(name);
        }
        else
        {
            Should.Throw<ArgumentException>(() => RefName.ValidateBranch(name));
        }
    }

    [Fact]
    public void Validate_RejectsTheShorthandForHead() =>
        Should.Throw<ArgumentException>(() => RefName.ValidateBranch("@"));
}
