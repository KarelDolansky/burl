using Burl.Host.Cli;
using Burl.Host.Features.App;
using Burl.Host.Tests.Infrastructure;
using Burl.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Burl.Host.Tests.Features;

/// <summary><c>burl diff</c> validated with git against a real repository, like the launching process does.</summary>
public sealed class LaunchRequestResolverTests : IAsyncLifetime
{
    private readonly TestRepository _repository = TestRepository.Create();
    private TestBurlHost _host = null!;
    private string _first = null!;
    private string _second = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private LaunchRequestResolver Resolver => _host.Services.GetRequiredService<LaunchRequestResolver>();

    private string WorkingTree => Path.GetFullPath(_repository.Path);

    public async ValueTask InitializeAsync()
    {
        _repository.WriteFile("src/app.ts", "one\n");
        _repository.WriteFile("src/gone.ts", "gone\n");
        _repository.WriteFile("README.md", "readme\n");
        _first = _repository.Commit("First");
        _repository.WriteFile("src/app.ts", "two\n");
        _second = _repository.Commit("Second");
        _repository.DeleteFile("src/gone.ts");
        _host = await TestBurlHost.StartAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        _repository.Dispose();
    }

    [Fact]
    public async Task A_launch_without_diff_opens_its_path()
    {
        var request = await Resolver.ResolveAsync(new LaunchOptions(false, null, false, Path: WorkingTree), WorkingTree, Ct);

        request.ShouldBe(new LaunchRequest(WorkingTree, IsExplicit: true));
    }

    [Fact]
    public async Task Diff_resolves_the_revision_to_a_commit_and_keeps_what_was_typed()
    {
        var target = await ResolveAsync(WorkingTree, new DiffCommand(false, ["HEAD~1"], []));

        target.Revision.ShouldBe(_first);
        target.RevisionLabel.ShouldBe("HEAD~1");
        target.Staged.ShouldBeFalse();
        target.Paths.ShouldBeEmpty();
    }

    [Fact]
    public async Task Diff_paths_are_relative_to_the_current_directory()
    {
        var src = Path.Combine(WorkingTree, "src");

        var target = await ResolveAsync(src, new DiffCommand(true, [], ["app.ts", "../README.md", "gone.ts", "."]));

        target.Staged.ShouldBeTrue();
        target.Paths.ShouldBe(["src/app.ts", "README.md", "src/gone.ts", "src"]);
    }

    [Fact]
    public async Task Diff_tells_revisions_and_paths_apart_without_a_double_dash()
    {
        var target = await ResolveAsync(WorkingTree, new DiffCommand(false, [_second[..10], "src"], []));

        target.Revision.ShouldBe(_second);
        target.Paths.ShouldBe(["src"]);
    }

    [Theory]
    [InlineData("nope", "'nope' is neither a revision nor a path")]
    [InlineData("main..HEAD", "Comparing two revisions is not supported yet")]
    public async Task Diff_rejects_what_git_would_not_understand(string argument, string message)
    {
        var exception = await Should.ThrowAsync<LaunchValidationException>(
            () => ResolveAsync(WorkingTree, new DiffCommand(false, [argument], [])));

        exception.Message.ShouldContain(message);
    }

    [Fact]
    public async Task Diff_rejects_two_revisions()
    {
        var exception = await Should.ThrowAsync<LaunchValidationException>(
            () => Resolver.ResolveAsync(Options(new DiffCommand(false, ["HEAD~1", "HEAD"], [])), WorkingTree, Ct));

        exception.Message.ShouldContain("Comparing two revisions");
    }

    [Fact]
    public async Task Diff_rejects_an_argument_that_is_both_a_revision_and_a_path()
    {
        _repository.Git("branch", "README.md");

        var exception = await Should.ThrowAsync<LaunchValidationException>(
            () => ResolveAsync(WorkingTree, new DiffCommand(false, ["README.md"], [])));

        exception.Message.ShouldContain("use '--'");
    }

    [Theory]
    [InlineData("missing.txt", "did not match any file known to git")]
    [InlineData("../outside.txt", "is outside the repository")]
    [InlineData(".git/config", "inside a .git directory")]
    public async Task Diff_rejects_paths_git_does_not_know(string path, string message)
    {
        var exception = await Should.ThrowAsync<LaunchValidationException>(
            () => ResolveAsync(WorkingTree, new DiffCommand(false, [], [path])));

        exception.Message.ShouldContain(message);
    }

    [Fact]
    public async Task Diff_rejects_staged_with_a_revision()
    {
        var exception = await Should.ThrowAsync<LaunchValidationException>(
            () => ResolveAsync(WorkingTree, new DiffCommand(true, ["HEAD~1"], [])));

        exception.Message.ShouldContain("--staged <rev>");
    }

    [Fact]
    public async Task Diff_outside_a_repository_explains_it()
    {
        var outside = Directory.CreateTempSubdirectory("burl-not-a-repo-");
        try
        {
            await Should.ThrowAsync<LaunchValidationException>(
                () => Resolver.ResolveAsync(Options(new DiffCommand(false, [], [])), outside.FullName, Ct));
        }
        finally
        {
            outside.Delete();
        }
    }

    private async Task<LaunchTarget> ResolveAsync(string currentDirectory, DiffCommand diff)
    {
        var request = await Resolver.ResolveAsync(Options(diff), currentDirectory, Ct);
        request.Path.ShouldBe(WorkingTree);
        request.IsExplicit.ShouldBeTrue();
        return request.Target.ShouldNotBeNull();
    }

    private static LaunchOptions Options(DiffCommand diff) => new(false, null, false, Diff: diff);
}
