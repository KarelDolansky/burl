using System.CommandLine;
using Burl.Host.Cli;

namespace Burl.Host.Tests.Cli;

public sealed class BurlCommandLineTests
{
    private LaunchOptions? _launched;
    private bool? _integrated;

    private int Invoke(params string[] args)
    {
        var root = BurlCommandLine.Create(
            options =>
            {
                _launched = options;
                return 0;
            },
            (integrate, _, _) =>
            {
                _integrated = integrate;
                return 0;
            });
        return root.Parse(args).Invoke(new InvocationConfiguration { Output = TextWriter.Null, Error = TextWriter.Null });
    }

    [Fact]
    public void No_arguments_launch_the_window_on_a_random_port()
    {
        Invoke().ShouldBe(0);

        _launched.ShouldBe(new LaunchOptions(Browser: false, Port: null, SmokeTest: false));
    }

    [Fact]
    public void Browser_port_and_smoke_test_are_passed_to_the_launch()
    {
        Invoke("--browser", "--port", "5180", "--smoke-test").ShouldBe(0);

        _launched.ShouldBe(new LaunchOptions(Browser: true, Port: 5180, SmokeTest: true));
    }

    [Fact]
    public void Print_start_url_implies_browser_mode()
    {
        Invoke("--print-start-url").ShouldBe(0);

        _launched.ShouldBe(new LaunchOptions(Browser: true, Port: null, SmokeTest: false, PrintStartUrl: true));
    }

    [Fact]
    public void A_path_is_passed_as_an_absolute_path()
    {
        var directory = Directory.CreateTempSubdirectory("burl-cli-");
        try
        {
            var relative = Path.GetRelativePath(Environment.CurrentDirectory, directory.FullName);

            Invoke(relative).ShouldBe(0);

            _launched!.Path.ShouldBe(directory.FullName);
        }
        finally
        {
            directory.Delete();
        }
    }

    [Fact]
    public void A_missing_path_fails_with_exit_code_1_without_launching()
    {
        Invoke(Path.Combine(Path.GetTempPath(), "burl-no-such-directory-" + Guid.NewGuid().ToString("N"))).ShouldBe(1);

        _launched.ShouldBeNull();
    }

    [Fact]
    public void An_empty_path_is_refused()
    {
        var (code, error) = InvokeWithError("");

        code.ShouldBe(1);
        error.ShouldContain("The path is empty.");
        _launched.ShouldBeNull();
    }

    [Theory]
    [InlineData("diff")]
    [InlineData("log")]
    [InlineData("show")]
    [InlineData("blame", "a.txt")]
    public void A_path_before_a_command_is_where_the_command_runs(params string[] command)
    {
        using var directory = new TestDirectoryScope();

        Invoke([directory.Path, .. command]).ShouldBe(0);

        _launched!.Path.ShouldBe(directory.Path);
        _launched.NeedsGit.ShouldBeTrue();
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("65536")]
    [InlineData("abc")]
    public void Invalid_port_fails_with_exit_code_1_without_launching(string port)
    {
        Invoke("--port", port).ShouldBe(1);

        _launched.ShouldBeNull();
    }

    [Fact]
    public void Unknown_option_fails_with_exit_code_1_without_launching()
    {
        Invoke("--no-such-flag").ShouldBe(1);

        _launched.ShouldBeNull();
    }

    [Theory]
    [InlineData("--integrate", true)]
    [InlineData("--unintegrate", false)]
    public void Desktop_integration_runs_instead_of_a_launch(string option, bool integrate)
    {
        Invoke(option).ShouldBe(0);

        _integrated.ShouldBe(integrate);
        _launched.ShouldBeNull();
    }

    [Theory]
    [InlineData("--integrate", "--unintegrate")]
    [InlineData("--integrate", "--browser")]
    [InlineData("--unintegrate", ".")]
    public void Desktop_integration_is_used_alone(string first, string second)
    {
        Invoke(first, second).ShouldBe(1);

        _integrated.ShouldBeNull();
        _launched.ShouldBeNull();
    }

    [Fact]
    public void Smoke_test_option_is_hidden_from_help()
    {
        var output = new StringWriter();
        var root = BurlCommandLine.Create(_ => 0);

        root.Parse("--help").Invoke(new InvocationConfiguration { Output = output });

        var help = output.ToString();
        help.ShouldContain("--browser");
        help.ShouldContain("--port");
        help.ShouldNotContain("--smoke-test");
        help.ShouldNotContain("--applicationName");
        help.ShouldNotContain("--integrate");
    }

    [Theory]
    [InlineData("--staged")]
    [InlineData("--cached")]
    public void Diff_staged_focuses_on_staged_changes(string flag)
    {
        Invoke("diff", flag).ShouldBe(0);

        _launched!.Diff.ShouldBe(new DiffCommand(Staged: true, [], []), new DiffCommandComparer());
    }

    [Fact]
    public void Diff_separates_revisions_from_paths_at_the_double_dash()
    {
        Invoke("diff", "--port", "5180", "HEAD~1", "--", "src", "--staged").ShouldBe(0);

        _launched!.Port.ShouldBe(5180);
        _launched.Diff.ShouldBe(new DiffCommand(Staged: false, ["HEAD~1"], ["src", "--staged"]), new DiffCommandComparer());
    }

    [Fact]
    public void Diff_without_a_double_dash_leaves_revisions_and_paths_to_git()
    {
        Invoke("diff", "main", "README.md", "--browser").ShouldBe(0);

        _launched!.Browser.ShouldBeTrue();
        _launched.Diff.ShouldBe(new DiffCommand(Staged: false, ["main", "README.md"], []), new DiffCommandComparer());
    }

    [Fact]
    public void Diff_rejects_an_unknown_git_flag_by_name()
    {
        var error = new StringWriter();
        var root = BurlCommandLine.Create(options =>
        {
            _launched = options;
            return 0;
        });

        root.Parse(["diff", "--stat"]).Invoke(new InvocationConfiguration { Output = TextWriter.Null, Error = error }).ShouldNotBe(0);

        _launched.ShouldBeNull();
        error.ToString().ShouldContain("--stat");
    }

    [Fact]
    public void Log_separates_revisions_from_paths_at_the_double_dash()
    {
        Invoke("log", "main..topic", "^v1.0", "--", "src", "-L").ShouldBe(0);

        _launched!.Log.ShouldNotBeNull();
        _launched.Log.Arguments.ShouldBe(["main..topic", "^v1.0"]);
        _launched.Log.Paths.ShouldBe(["src", "-L"]);
        _launched.Diff.ShouldBeNull();
    }

    [Fact]
    public void Log_without_arguments_leaves_the_default_to_the_launch()
    {
        Invoke("log", "--browser").ShouldBe(0);

        _launched!.Browser.ShouldBeTrue();
        _launched.Log.ShouldNotBeNull();
        _launched.Log.Arguments.ShouldBeEmpty();
        _launched.Log.Paths.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("log", "--oneline")]
    [InlineData("log", "--follow")]
    [InlineData("show", "--stat")]
    [InlineData("blame", "-w")]
    public void Log_show_and_blame_reject_an_unknown_git_flag_by_name(string command, string flag)
    {
        var (code, error) = InvokeWithError(command, flag);

        code.ShouldBe(1);
        _launched.ShouldBeNull();
        error.ShouldContain($"burl {command}");
        error.ShouldContain(flag);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("HEAD~2")]
    public void Show_takes_one_optional_revision(string? revision)
    {
        Invoke(revision is null ? ["show"] : ["show", revision]).ShouldBe(0);

        _launched!.Show.ShouldBe(new ShowCommand(revision));
    }

    [Theory]
    [InlineData("show", "main", "topic")]
    [InlineData("show", "main", "--", "README.md")]
    public void Show_refuses_more_than_one_revision_and_paths(params string[] args)
    {
        var (code, error) = InvokeWithError(args);

        code.ShouldBe(1);
        _launched.ShouldBeNull();
        error.ShouldContain("at most one revision");
    }

    [Theory]
    [InlineData("-L", "3,7:src/app.ts", 3, 7, "src/app.ts")]
    [InlineData("-L3,+2:a.txt", null, 3, 4, "a.txt")]
    [InlineData("-L", "5,-2:a.txt", 4, 5, "a.txt")]
    [InlineData("-L", "7,3:a.txt", 3, 7, "a.txt")]
    [InlineData("-L", "3,:a.txt", 3, int.MaxValue, "a.txt")]
    [InlineData("-L", "3:a.txt", 3, int.MaxValue, "a.txt")]
    [InlineData("-L", ",3:a.txt", 1, 3, "a.txt")]
    [InlineData("-L", "2,-5:a.txt", 1, 2, "a.txt")]
    [InlineData("-L", "1,2:dir/a:b.txt", 1, 2, "dir/a:b.txt")]
    public void Log_takes_a_range_of_lines_in_git_syntax(string option, string? value, int start, int end, string file)
    {
        Invoke(value is null ? ["log", option, "HEAD~1"] : ["log", option, value, "HEAD~1"]).ShouldBe(0);

        _launched!.Log.ShouldNotBeNull();
        _launched.Log.Lines.ShouldBe(new LineRangeArgument(start, end, file));
        _launched.Log.Arguments.ShouldBe(["HEAD~1"]);
    }

    [Theory]
    [InlineData("0,2:a.txt", "invalid line number '0'")]
    [InlineData("4,+0:a.txt", "invalid empty range")]
    [InlineData("4,-:a.txt", "invalid empty range")]
    [InlineData("x,2:a.txt", "invalid line number 'x'")]
    [InlineData("1,2", "is not 'start,end:file'")]
    [InlineData("1,2:", "is not 'start,end:file'")]
    [InlineData(":main:a.txt", "only line numbers are supported")]
    [InlineData("/start/,+2:a.txt", "only line numbers are supported")]
    public void Log_rejects_a_range_of_lines_git_would_not_take_or_burl_does_not_support(string value, string message)
    {
        var (code, error) = InvokeWithError("log", "-L", value);

        code.ShouldBe(1);
        _launched.ShouldBeNull();
        error.ShouldContain(message);
    }

    [Theory]
    [InlineData("src/app.ts:12")]
    [InlineData("--", "-odd.txt")]
    public void Blame_takes_one_file_with_an_optional_line(params string[] args)
    {
        Invoke(["blame", .. args]).ShouldBe(0);

        _launched!.Blame.ShouldBe(new BlameCommand(args[^1]));
    }

    [Theory]
    [InlineData("blame")]
    [InlineData("blame", "a.txt", "b.txt")]
    public void Blame_refuses_anything_but_one_file(params string[] args)
    {
        var (code, error) = InvokeWithError(args);

        code.ShouldBe(1);
        _launched.ShouldBeNull();
        error.ShouldContain("burl blame takes one file");
    }

    [Fact]
    public void Difftool_takes_two_files_and_the_name_from_git()
    {
        using var directory = new TestDirectoryScope();
        var old = directory.Write("old/app.txt");
        var current = directory.Write("new/app.txt");

        Invoke("difftool", old, current).ShouldBe(0);
        _launched!.Difftool.ShouldBe(new DifftoolCommand(old, current, "app.txt", old, current));
        _launched.IsStandalone.ShouldBeTrue();

        Invoke("difftool", old, current, "src/app.txt").ShouldBe(0);
        _launched!.Difftool.ShouldBe(new DifftoolCommand(old, current, "src/app.txt", "Old", "New"));
    }

    [Fact]
    public void Difftool_takes_the_null_device_for_an_added_or_deleted_file()
    {
        using var directory = new TestDirectoryScope();
        var file = directory.Write("app.txt");

        Invoke("difftool", "/dev/null", file, "app.txt").ShouldBe(0);
        _launched!.Difftool.ShouldBe(new DifftoolCommand(null, file, "app.txt", "Old", "New"));

        Invoke("difftool", file, "/dev/null", "app.txt").ShouldBe(0);
        _launched!.Difftool.ShouldBe(new DifftoolCommand(file, null, "app.txt", "Old", "New"));
    }

    [Fact]
    public void Difftool_refuses_what_it_cannot_compare()
    {
        using var directory = new TestDirectoryScope();
        var file = directory.Write("app.txt");

        void Refuses(string reason, params string[] args)
        {
            var (code, error) = InvokeWithError(["difftool", .. args]);
            code.ShouldBe(1);
            _launched.ShouldBeNull();
            error.ShouldContain(reason);
        }

        if (!OperatingSystem.IsWindows())
        {
            var broken = file + ".link";
            File.CreateSymbolicLink(broken, "nowhere");
            Refuses("does not exist", broken, file);
        }

        Refuses("takes two files");
        Refuses("takes two files", file);
        Refuses("takes two files", file, file, "name", "more");
        Refuses("does not exist", file, file + ".missing");
        Refuses("--dir-diff", directory.Path, file);
        Refuses("at least one file", "/dev/null", "/dev/null");
        Refuses("does not support the git option '-y'", "-y", file, file);
    }

    [Fact]
    public void Difftool_takes_no_path_before_the_command()
    {
        using var directory = new TestDirectoryScope();
        var file = directory.Write("app.txt");

        var (code, error) = InvokeWithError(directory.Path, "difftool", file, file);

        code.ShouldBe(1);
        error.ShouldContain("takes no path before the command");
        _launched.ShouldBeNull();
    }

    private (int Code, string Error) InvokeWithError(params string[] args)
    {
        var error = new StringWriter();
        var root = BurlCommandLine.Create(options =>
        {
            _launched = options;
            return 0;
        });
        var code = root.Parse(args).Invoke(new InvocationConfiguration { Output = TextWriter.Null, Error = error });
        return (code, error.ToString());
    }

    private sealed class DiffCommandComparer : IEqualityComparer<DiffCommand?>
    {
        public bool Equals(DiffCommand? x, DiffCommand? y) =>
            x is not null && y is not null && x.Staged == y.Staged && x.Arguments.SequenceEqual(y.Arguments) && x.Paths.SequenceEqual(y.Paths);

        public int GetHashCode(DiffCommand? obj) => obj?.Staged.GetHashCode() ?? 0;
    }

    private sealed class TestDirectoryScope : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("burl-cli-").FullName;

        public string Write(string name)
        {
            var file = System.IO.Path.GetFullPath(System.IO.Path.Combine(Path, name));
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "text\n");
            return file;
        }

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
