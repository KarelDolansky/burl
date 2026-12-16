using System.CommandLine;
using Burl.Host.Cli;

namespace Burl.Host.Tests.Cli;

public sealed class BurlCommandLineTests
{
    private LaunchOptions? _launched;

    private int Invoke(params string[] args)
    {
        var root = BurlCommandLine.Create(options =>
        {
            _launched = options;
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
    }
}
