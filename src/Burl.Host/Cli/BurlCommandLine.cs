using System.CommandLine;
using System.CommandLine.Parsing;
using System.Globalization;
using System.Net;
using Burl.Core.Ssh;
using Burl.Host.Hosting;

namespace Burl.Host.Cli;

/// <summary>Command-line definition. Parsing and validation only; the launch itself is delegated.</summary>
public static class BurlCommandLine
{
    /// <param name="launch">Starts Burl.</param>
    /// <param name="integrate">Runs <c>--integrate</c> (<see langword="true"/>) or <c>--unintegrate</c> and returns the exit code.</param>
    public static RootCommand Create(Func<LaunchOptions, int> launch, Func<bool, TextWriter, TextWriter, int>? integrate = null)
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

        // Documented in the README for the Linux AppImage; hidden from help and completion, which list everyday options.
        var integrateOption = new Option<bool>("--integrate")
        {
            Description = "Add the burl command, a menu entry and 'Open in Burl' for the installed AppImage (Linux)",
            Hidden = true,
        };

        var unintegrateOption = new Option<bool>("--unintegrate")
        {
            Description = "Remove what --integrate added (Linux)",
            Hidden = true,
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
                if (text.Length == 0)
                {
                    result.AddError("The path is empty.");
                    return null;
                }

                if (SshLocation.LooksRemote(text))
                {
                    try
                    {
                        if (SshLocation.TryParse(text, out var remote))
                        {
                            return remote.ToString();
                        }
                    }
                    catch (ArgumentException e)
                    {
                        result.AddError(e.Explanation());
                        return null;
                    }
                }

                try
                {
                    var full = Path.GetFullPath(text);
                    if (Directory.Exists(full) || File.Exists(full))
                    {
                        return full;
                    }

                    result.AddError($"'{text}' does not exist.");
                }
                catch (IOException)
                {
                    result.AddError($"'{text}' cannot be found: the current directory does not exist any more.");
                }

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
            integrateOption,
            unintegrateOption,
        };

        root.Validators.Add(result =>
        {
            var desktop = new[] { integrateOption, unintegrateOption }.Count(option => result.GetValue(option));
            var others = result.Children.Count(child =>
                child is ArgumentResult { Tokens.Count: > 0 }
                || (child is OptionResult { Implicit: false } option && option.Option != integrateOption && option.Option != unintegrateOption));
            if (desktop > 1 || (desktop == 1 && others > 0))
            {
                result.AddError("--integrate and --unintegrate are used alone.");
            }
        });

        root.SetAction(parseResult => parseResult.GetValue(integrateOption) || parseResult.GetValue(unintegrateOption)
            ? (integrate ?? throw new InvalidOperationException("No desktop integration is configured."))(
                parseResult.GetValue(integrateOption),
                parseResult.InvocationConfiguration.Output,
                parseResult.InvocationConfiguration.Error)
            : launch(new LaunchOptions(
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
            Description = "A revision to compare the working tree with, then paths; '--' separates them as in git. A range a..b or a...b compares two revisions",
            Arity = ArgumentArity.ZeroOrMore,
        };

        var diff = new Command("diff", "Show the Changes view, or two revisions in the Compare view, of the repository in the current directory")
        {
            staged,
            diffArguments,
        };

        LaunchOptions Subcommand(ParseResult parseResult) => new(
            Browser: parseResult.GetValue(browser) || parseResult.GetValue(printStartUrl),
            Port: parseResult.GetValue(port),
            SmokeTest: false,
            Path: parseResult.GetValue(path),
            PrintStartUrl: parseResult.GetValue(printStartUrl));

        diff.SetAction(parseResult =>
        {
            var (before, after) = SplitAtDoubleDash(parseResult, diffArguments);
            return RefuseGitOption(parseResult, "diff", before)
                ?? launch(Subcommand(parseResult) with { Diff = new DiffCommand(parseResult.GetValue(staged), before, after) });
        });

        var logArguments = new Argument<string[]>("revision-range-and-paths")
        {
            Description = "Revisions, ^exclusions and a..b / a...b ranges (default: HEAD), then paths; '--' separates them as in git",
            Arity = ArgumentArity.ZeroOrMore,
        };

        var lines = new Option<LineRangeArgument?>("-L")
        {
            Description = "Show the history of a range of lines of a file, as git log -L; the file is relative to the current directory",
            HelpName = LineRangeArgument.Syntax,
            CustomParser = result =>
            {
                var range = LineRangeArgument.Parse(result.Tokens.Single().Value, out var error);
                if (error is not null)
                {
                    result.AddError(error);
                }

                return range;
            },
        };

        var log = new Command("log", "Show the History view of the repository in the current directory")
        {
            lines,
            logArguments,
        };

        log.SetAction(parseResult =>
        {
            var (before, after) = SplitAtDoubleDash(parseResult, logArguments);
            return RefuseGitOption(parseResult, "log", before)
                ?? launch(Subcommand(parseResult) with { Log = new LogCommand(before, after, parseResult.GetValue(lines)) });
        });

        var showArguments = new Argument<string[]>("revision")
        {
            Description = "The commit to show (default: HEAD)",
            Arity = ArgumentArity.ZeroOrMore,
        };

        var show = new Command("show", "Show a commit in the History view of the repository in the current directory")
        {
            showArguments,
        };

        show.SetAction(parseResult =>
        {
            var (before, after) = SplitAtDoubleDash(parseResult, showArguments);
            if (RefuseGitOption(parseResult, "show", before) is { } refused)
            {
                return refused;
            }

            if (before.Length > 1 || after.Length > 0)
            {
                parseResult.InvocationConfiguration.Error.WriteLine("burl: burl show takes at most one revision and no paths.");
                return 1;
            }

            return launch(Subcommand(parseResult) with { Show = new ShowCommand(before.FirstOrDefault()) });
        });

        var blameArguments = new Argument<string[]>("file[:line]")
        {
            Description = "A file of HEAD, relative to the current directory, and the line to show",
            Arity = ArgumentArity.ZeroOrMore,
        };

        var blame = new Command("blame", "Show a file of the repository in the current directory with the commit of each line")
        {
            blameArguments,
        };

        blame.SetAction(parseResult =>
        {
            var (before, after) = SplitAtDoubleDash(parseResult, blameArguments);
            if (RefuseGitOption(parseResult, "blame", before) is { } refused)
            {
                return refused;
            }

            if (before.Length + after.Length != 1)
            {
                parseResult.InvocationConfiguration.Error.WriteLine("burl: burl blame takes one file: burl blame <file>[:<line>].");
                return 1;
            }

            return launch(Subcommand(parseResult) with { Blame = new BlameCommand(before.Concat(after).Single()) });
        });

        var difftoolArguments = new Argument<string[]>("old new [name]")
        {
            Description = "The two files to compare and the name to show; /dev/null stands for a missing file",
            Arity = ArgumentArity.ZeroOrMore,
        };

        var difftool = new Command("difftool", "Compare two files in a window of their own and wait until it is closed, as the tool of git difftool")
        {
            difftoolArguments,
        };

        difftool.SetAction(parseResult =>
        {
            var (before, after) = SplitAtDoubleDash(parseResult, difftoolArguments);
            if (RefuseGitOption(parseResult, "difftool", before) is { } refused)
            {
                return refused;
            }

            if (parseResult.GetValue(path) is not null)
            {
                parseResult.InvocationConfiguration.Error.WriteLine("burl: burl difftool compares two files; it takes no path before the command.");
                return 1;
            }

            if (DifftoolCommand.Parse([.. before, .. after], out var error) is not { } command)
            {
                parseResult.InvocationConfiguration.Error.WriteLine($"burl: {error}");
                return 1;
            }

            return launch(Subcommand(parseResult) with { Difftool = command });
        });

        root.Subcommands.Add(diff);
        root.Subcommands.Add(log);
        root.Subcommands.Add(show);
        root.Subcommands.Add(blame);
        root.Subcommands.Add(difftool);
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

    /// <summary>Prints an error and returns 1 when an argument before <c>--</c> is a git option Burl does not support.</summary>
    private static int? RefuseGitOption(ParseResult parseResult, string command, IEnumerable<string> before)
    {
        if (before.FirstOrDefault(argument => argument.Length > 1 && argument.StartsWith('-')) is not { } unsupported)
        {
            return null;
        }

        parseResult.InvocationConfiguration.Error.WriteLine($"burl: burl {command} does not support the git option '{unsupported}'.");
        return 1;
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
