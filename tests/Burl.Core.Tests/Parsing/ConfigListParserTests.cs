using Burl.Core.Git;
using Burl.Core.Parsing;
using Burl.Core.Tests.Infrastructure;
using Burl.Testing;

namespace Burl.Core.Tests.Parsing;

public sealed class ConfigListParserTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();

    public void Dispose() => _repository.Dispose();

    [Fact]
    public async Task Parse_ReadsScopeOriginKeyAndValue()
    {
        _repository.Git("config", "burl.Sub Section.name", "value with spaces");
        _repository.Git("config", "burl.multi", "line one\nline two");
        File.AppendAllText(Path.Combine(_repository.GitDirectory, "config"), "[burl]\n\tflag\n");

        var entries = await ListAsync(new KeyValuePair<string, string>("burl.fromcommand", "x"));

        entries.ShouldContain(new ConfigEntry("local", "file:.git/config", "burl.Sub Section.name", "value with spaces"));
        entries.ShouldContain(new ConfigEntry("local", "file:.git/config", "burl.multi", "line one\nline two"));
        entries.ShouldContain(new ConfigEntry("local", "file:.git/config", "burl.flag", null));
        var fromCommand = entries.Single(e => e.Key == "burl.fromcommand");
        fromCommand.Scope.ShouldBe("command");
        fromCommand.IsRepositoryLocal.ShouldBeFalse();
        entries.Single(e => e.Key == "burl.flag").IsRepositoryLocal.ShouldBeTrue();
    }

    [Fact]
    public async Task Parse_ReportsIncludedFilesAsRepositoryLocal()
    {
        File.WriteAllText(Path.Combine(_repository.GitDirectory, "extra.config"), "[burl]\n\tincluded = yes\n");
        _repository.Git("config", "include.path", "extra.config");

        var entry = (await ListAsync()).Single(e => e.Key == "burl.included");

        entry.Scope.ShouldBe("local");
        entry.Origin.ShouldEndWith("extra.config");
    }

    [Fact]
    public void Parse_RejectsOutputWithoutScopeAndOrigin() =>
        Should.Throw<GitOutputException>(() => ConfigListParser.Parse("core.bare\nfalse\0"u8));

    private async Task<IReadOnlyList<ConfigEntry>> ListAsync(params KeyValuePair<string, string>[] overrides)
    {
        var request = new GitRequest(_repository.Path, "config", "--list", "--show-scope", "--show-origin", "-z")
        {
            ConfigOverrides = overrides,
        };
        var result = await Runners.Create().RunAsync(request, TestContext.Current.CancellationToken);
        return ConfigListParser.Parse(result.StandardOutput.Span);
    }
}
