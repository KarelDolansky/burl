using System.CommandLine;
using System.CommandLine.Parsing;
using System.Globalization;
using System.Net;

namespace Burl.Host.Cli;

/// <summary>Command-line definition. Parsing and validation only; the launch itself is delegated.</summary>
public static class BurlCommandLine
{
    public static RootCommand Create(Func<LaunchOptions, int> launch)
    {
        ArgumentNullException.ThrowIfNull(launch);

        var browser = new Option<bool>("--browser")
        {
            Description = "Open in the default browser instead of a window",
            Recursive = true,
        };

        var port = new Option<int?>("--port")
        {
            Description = "Listen on a fixed port (default: a random free port)",
            HelpName = "n",
            Recursive = true,
            CustomParser = result =>
            {
                var text = result.Tokens.Single().Value;
                if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
                    && value is > IPEndPoint.MinPort and <= IPEndPoint.MaxPort)
                {
                    return value;
                }

                result.AddError($"--port must be a number between 1 and {IPEndPoint.MaxPort}, got '{text}'.");
                return null;
            },
        };

        var smokeTest = new Option<bool>("--smoke-test")
        {
            Description = "Open the UI, wait for the frontend to report ready, then exit",
            Hidden = true,
        };

        var printStartUrl = new Option<bool>("--print-start-url")
        {
            Description = "Serve in browser mode without opening a browser; print the start URL, which carries the session token",
            Hidden = true,
            Recursive = true,
        };

        // .NET build tooling (OpenAPI document generation via HostFactoryResolver) starts the entry point with
        // --applicationName=<assembly>; it then stops the app when the host is built. Accepted and ignored.
        var applicationName = new Option<string>("--applicationName")
        {
            Hidden = true,
        };

        var path = new Argument<string?>("path")
        {
            Description = "Open the repository containing <path> (default: the current directory)",
            Arity = ArgumentArity.ZeroOrOne,
            CustomParser = result =>
            {
                var text = result.Tokens.Single().Value;
                var full = Path.GetFullPath(text);
                if (Directory.Exists(full) || File.Exists(full))
                {
                    return full;
                }

                result.AddError($"'{text}' does not exist.");
                return null;
            },
        };

        var root = new RootCommand("Burl – fast Git repository viewer")
        {
            path,
            browser,
            port,
            smokeTest,
            printStartUrl,
            applicationName,
        };

        root.SetAction(parseResult => launch(new LaunchOptions(
            Browser: parseResult.GetValue(browser) || parseResult.GetValue(printStartUrl),
            Port: parseResult.GetValue(port),
            SmokeTest: parseResult.GetValue(smokeTest),
            Path: parseResult.GetValue(path),
            PrintStartUrl: parseResult.GetValue(printStartUrl))));

        var staged = new Option<bool>("--staged", "--cached")
        {
            Description = "Focus on staged changes (index vs HEAD)",
        };

        var diffArguments = new Argument<string[]>("revision-and-paths")
        {
            Description = "A revision to compare the working tree with, then paths; '--' separates them as in git",
            Arity = ArgumentArity.ZeroOrMore,
        };

        var diff = new Command("diff", "Show the Changes view of the repository in the current directory")
        {
            staged,
            diffArguments,
        };

        diff.SetAction(parseResult =>
        {
            var (before, after) = SplitAtDoubleDash(parseResult, diffArguments);
            if (before.FirstOrDefault(argument => argument.Length > 1 && argument.StartsWith('-')) is { } unsupported)
            {
                parseResult.InvocationConfiguration.Error.WriteLine($"burl: burl diff does not support the git option '{unsupported}'.");
                return 1;
            }

            return launch(new LaunchOptions(
                Browser: parseResult.GetValue(browser) || parseResult.GetValue(printStartUrl),
                Port: parseResult.GetValue(port),
                SmokeTest: false,
                PrintStartUrl: parseResult.GetValue(printStartUrl),
                Diff: new DiffCommand(parseResult.GetValue(staged), before, after)));
        });

        root.Subcommands.Add(diff);
        root.Subcommands.Add(CreateCompletionCommand());
        return root;
    }

    private static Command CreateCompletionCommand()
    {
        var shell = new Argument<string>("shell")
        {
            Description = "The shell to print the completion script for",
        };
        shell.AcceptOnlyFromAmong([.. ShellCompletion.Shells]);

        var completion = new Command("completion", "Print the shell completion script")
        {
            shell,
        };

        completion.SetAction(parseResult =>
        {
            parseResult.InvocationConfiguration.Output.Write(ShellCompletion.Script(parseResult.GetRequiredValue(shell)));
            return 0;
        });

        return completion;
    }

    /// <summary>Arguments before and after <c>--</c>; the parser keeps them in order but drops the separator.</summary>
    private static (string[] Before, string[] After) SplitAtDoubleDash(ParseResult parseResult, Argument<string[]> argument)
    {
        var values = parseResult.GetValue(argument) ?? [];
        var tokens = parseResult.Tokens;
        var separator = tokens.ToList().FindIndex(token => token.Type == TokenType.DoubleDash);
        if (separator < 0)
        {
            return (values, []);
        }

        var argumentTokens = parseResult.GetResult(argument)?.Tokens ?? [];
        var before = argumentTokens.Count(token => IndexOf(tokens, token) < separator);
        return (values[..before], values[before..]);
    }

    private static int IndexOf(IReadOnlyList<Token> tokens, Token token)
    {
        for (var i = 0; i < tokens.Count; i++)
        {
            if (ReferenceEquals(tokens[i], token))
            {
                return i;
            }
        }

        return -1;
    }
}
