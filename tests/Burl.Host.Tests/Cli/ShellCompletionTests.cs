using System.CommandLine;
using System.Text.RegularExpressions;
using Burl.Host.Cli;

namespace Burl.Host.Tests.Cli;

public sealed class ShellCompletionTests
{
    public static TheoryData<string> Shells => [.. ShellCompletion.Shells];

    private static (int ExitCode, string Output, string Error) Invoke(params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var root = BurlCommandLine.Create(_ => throw new InvalidOperationException("burl completion must not launch the app."));
        var exitCode = root.Parse(args).Invoke(new InvocationConfiguration { Output = output, Error = error });
        return (exitCode, output.ToString(), error.ToString());
    }

    [Theory]
    [InlineData("zsh", "#compdef burl")]
    [InlineData("bash", "complete -F _burl burl")]
    [InlineData("powershell", "Register-ArgumentCompleter -Native -CommandName 'burl', 'burl.exe'")]
    public void Completion_prints_the_embedded_script_of_the_shell(string shell, string expected)
    {
        var (exitCode, output, error) = Invoke("completion", shell);

        exitCode.ShouldBe(0);
        error.ShouldBeEmpty();
        output.ShouldBe(ShellCompletion.Script(shell));
        output.ShouldContain(expected);
    }

    [Fact]
    public void An_unknown_shell_is_refused()
    {
        var (exitCode, _, error) = Invoke("completion", "fish");

        exitCode.ShouldBe(1);
        error.ShouldContain("fish");
    }

    [Fact]
    public void The_shell_is_required()
    {
        Invoke("completion").ExitCode.ShouldBe(1);
    }

    [Fact]
    public void Script_refuses_an_unknown_shell()
    {
        Should.Throw<ArgumentOutOfRangeException>(() => ShellCompletion.Script("fish"));
    }

    [Theory]
    [MemberData(nameof(Shells))]
    public void The_script_completes_every_visible_command_and_option(string shell)
    {
        var script = ShellCompletion.Script(shell);
        var root = BurlCommandLine.Create(_ => 0);

        var missing = Words(root)
            .Concat(ShellCompletion.Shells)
            .Where(word => !Regex.IsMatch(script, $@"(?<![\w-]){Regex.Escape(word)}(?![\w-])"))
            .ToList();

        missing.ShouldBeEmpty();
    }

    private static IEnumerable<string> Words(Command command)
    {
        foreach (var option in command.Options.Where(option => !option.Hidden))
        {
            foreach (var name in option.Aliases.Prepend(option.Name).Where(name => name.StartsWith("--", StringComparison.Ordinal) || Regex.IsMatch(name, "^-[A-Za-z]$")))
            {
                yield return name;
            }
        }

        foreach (var subcommand in command.Subcommands.Where(subcommand => !subcommand.Hidden))
        {
            yield return subcommand.Name;
            foreach (var word in Words(subcommand))
            {
                yield return word;
            }
        }
    }
}
