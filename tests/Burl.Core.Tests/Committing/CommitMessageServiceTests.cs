using Burl.Core.Committing;
using Burl.Core.Git;
using Burl.Core.Tests.Infrastructure;
using Burl.Testing;

namespace Burl.Core.Tests.Committing;

[Collection(nameof(RunsAlone))]
public sealed class CommitMessageServiceTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly DirectoryInfo _outside = Directory.CreateTempSubdirectory("burl-template-");

    public void Dispose()
    {
        _repository.Dispose();
        _outside.Delete(recursive: true);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<CommitMessageHelp> ReadAsync()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        return await CommitMessageService.ReadAsync(context, Token);
    }

    [Fact]
    public async Task ReadAsync_ListsRecentMessagesOnceNewestFirstWithoutMerges()
    {
        (await ReadAsync()).Recent.ShouldBeEmpty();

        foreach (var message in (string[])["First", "Fix – naïve\n\nWith a body.", "First", "Last"])
        {
            _repository.WriteFile("a.txt", Guid.NewGuid().ToString());
            _repository.Commit(message);
        }

        _repository.Git("switch", "--quiet", "--create", "topic", "HEAD~1");
        _repository.WriteFile("b.txt", "b\n");
        _repository.Commit("On a branch");
        _repository.Git("merge", "--quiet", "--message", "Merge", "main");

        var help = await ReadAsync();

        help.Recent.ShouldBe(["On a branch", "Last", "First", "Fix – naïve\n\nWith a body."], ignoreOrder: true);
        help.Recent[^1].ShouldBe("Fix – naïve\n\nWith a body.");
        help.Template.ShouldBeNull();
    }

    [Theory]
    [InlineData(null, "# About the format\r\nType: \r\n\r\n; Ticket: \r\n# End\r\n", "Type: \n\n; Ticket:")]
    [InlineData(";", "# Heading\n; comment\nBody\n", "# Heading\nBody")]
    [InlineData("auto", "# comment\nBody\n", "Body")]
    [InlineData(null, "# only comments\n", null)]
    public async Task ReadAsync_ReadsTheTemplateOfTheRepositoryWithoutComments(string? commentChar, string content, string? expected)
    {
        Assert.SkipWhen(commentChar == "auto" && InstalledGit.Version >= new GitVersion(3, 0, 0), "git 3.0 knows no 'auto'.");
        _repository.WriteFile("docs/template.txt", content);
        _repository.Git("config", "commit.template", "docs/template.txt");
        if (commentChar is not null)
        {
            _repository.Git("config", "core.commentChar", commentChar);
        }

        (await ReadAsync()).Template.ShouldBe(expected);

        _repository.Git("config", "commit.template", _repository.Git("rev-parse", "--show-toplevel") + "/docs/template.txt");
        (await ReadAsync()).Template.ShouldBe(expected);
    }

    [Fact]
    public async Task ReadAsync_DoesNotReadFilesOutsideTheWorkingTreeForTheRepositorysOwnConfig()
    {
        var secret = Path.Combine(_outside.FullName, "secret.txt");
        await File.WriteAllTextAsync(secret, "secret\n", Token);
        string[] paths =
        [
            secret.Replace('\\', '/'),
            Path.GetRelativePath(_repository.Path, secret).Replace('\\', '/'),
            "//server/share/template.txt",
            ".git/config",
            "missing.txt",
        ];

        foreach (var path in paths)
        {
            _repository.Git("config", "commit.template", path);
            (await ReadAsync()).Template.ShouldBeNull(path);
        }
    }

    [Fact]
    public async Task ReadAsync_ReadsTheTemplateOfTheUserFromAnywhere()
    {
        var template = Path.Combine(_outside.FullName, "template.txt");
        await File.WriteAllTextAsync(template, "Why:\n", Token);
        var userConfig = Environment.GetEnvironmentVariable("GIT_CONFIG_GLOBAL")!;
        _repository.Git("config", "--file", userConfig, "commit.template", template.Replace('\\', '/'));
        try
        {
            (await ReadAsync()).Template.ShouldBe("Why:");

            File.Delete(template);
            (await ReadAsync()).Template.ShouldBeNull();
        }
        finally
        {
            _repository.Git("config", "--file", userConfig, "--unset", "commit.template");
        }
    }
}
