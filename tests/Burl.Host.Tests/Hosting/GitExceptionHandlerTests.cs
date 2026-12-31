using Burl.Core.Branches;
using Burl.Core.Committing;
using Burl.Core.Files;
using Burl.Core.Git;
using Burl.Core.GitSettings;
using Burl.Core.Operations;
using Burl.Core.Refs;
using Burl.Core.Remotes;
using Burl.Core.Repositories;
using Burl.Core.Stashes;
using Burl.Core.Writing;
using Burl.Host.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Burl.Host.Tests.Hosting;

public sealed class GitExceptionHandlerTests
{
    private readonly IProblemDetailsService _problems = Substitute.For<IProblemDetailsService>();
    private ProblemDetailsContext? _written;

    public GitExceptionHandlerTests() =>
        _problems.TryWriteAsync(Arg.Do<ProblemDetailsContext>(context => _written = context)).Returns(true);

    public static TheoryData<Exception, int, string> Known => new()
    {
        { new UnauthorizedAccessException("Access to the path is denied."), StatusCodes.Status403Forbidden, "access-denied" },
        { new IOException("The disk is full."), StatusCodes.Status500InternalServerError, "file-access-failed" },
        { new DriveNotRespondingException("The drive does not answer."), StatusCodes.Status503ServiceUnavailable, "drive-not-responding" },
        { new FileNotFoundException("Could not find the file."), StatusCodes.Status500InternalServerError, "file-access-failed" },
        { new FilesHeldException(["a.txt"]), StatusCodes.Status409Conflict, "files-held" },
        { new NamesTooLongException(["a.txt"]), StatusCodes.Status409Conflict, "names-too-long" },
        { new ContentsNotDownloadedException(2, "error", inner: null), StatusCodes.Status409Conflict, "contents-not-downloaded" },
        { new DamagedContentsException(["a.txt"]), StatusCodes.Status409Conflict, "contents-damaged" },
        { new DamagedObjectsException("/repository/.git", ["objects/12/34"]), StatusCodes.Status409Conflict, "objects-damaged" },
        { new HeadUnreadableException("main"), StatusCodes.Status409Conflict, "head-unreadable" },
        { new RefNameCollidesException("Topic", "topic"), StatusCodes.Status409Conflict, "name-collides" },
        { new RefFileSharedException("topic", "Topic", isAnother: true), StatusCodes.Status409Conflict, "names-shared" },
        { new RemoteNamesCollideException(["Topic", "topic"], isPull: true, new GitRefusedException("error")), StatusCodes.Status409Conflict, "remote-names-collide" },
        { new GitCommandFailedException("git status", 128, "fatal: .git/index: index file smaller than expected"), StatusCodes.Status409Conflict, "index-damaged" },
        { new GitCommandFailedException("git status", 128, "fatal: not a git repository (or any of the parent directories): .git"), StatusCodes.Status404NotFound, "not-a-repository" },
        { new RefsDamagedException("packed-refs", "which holds branches and tags, is empty", "Run:", ["git fetch --all --tags"]), StatusCodes.Status409Conflict, "refs-damaged" },
        { new ConfigDamagedException("config", "/repository", ["git init"]), StatusCodes.Status409Conflict, "config-damaged" },
        { new OperationDamagedException(OperationInProgress.Merge, "MERGE_HEAD", "git would not make a merge.", "Abort it."), StatusCodes.Status409Conflict, "operation-damaged" },
        { new FilterFailedException("error", new InvalidOperationException()), StatusCodes.Status409Conflict, "filter-failed" },
        { new GitStoppedException("git switch ended."), StatusCodes.Status422UnprocessableEntity, "git-stopped" },
        { new DiskFullException(neededBytes: 2, freeBytes: 1), StatusCodes.Status409Conflict, "disk-full" },
        { new CloneNotCheckedOutException("/clone", "error", new GitCommandFailedException("git clone", 128, "error")), StatusCodes.Status422UnprocessableEntity, "clone-not-checked-out" },
        { new SettingsNotPutBackException("Not checked.", "/config", "/copy", new IOException("No access.")), StatusCodes.Status409Conflict, "git-setting-not-checked" },
        { new ChangesPutAsideException("1234567", StashPlace.List, new GitTimeoutException("git merge did not finish.")), StatusCodes.Status409Conflict, "changes-put-aside" },
        { new StashNotDroppedException(new RepositoryLockedException("The list is locked.")), StatusCodes.Status409Conflict, "stash-not-dropped" },
        { new FetchOverwritesBranchesException("origin", "+refs/heads/*:refs/heads/*"), StatusCodes.Status409Conflict, "fetch-overwrites-branches" },
        { new FilesInTheWayException(["a.txt"]), StatusCodes.Status409Conflict, "files-in-the-way" },
        { new LocalChangesInTheWayException(["a.txt"], areStaged: false), StatusCodes.Status409Conflict, "local-changes-in-the-way" },
        { new MarkedFilesChangedException(["a.txt"]), StatusCodes.Status409Conflict, "marked-files-changed" },
        { new MarkedFilesResetException("'git cat-file blob 1234567' prints it.", new GitRefusedException("error")), StatusCodes.Status409Conflict, "marked-files-reset" },
        { new RenamedInCaseException([new RenamedInCaseFile("read.md", "Read.md")], isStashKept: true), StatusCodes.Status409Conflict, "renamed-in-case" },
    };

    public static TheoryData<Exception> Unknown =>
        [new ObjectDisposedException("Something else"), new BadHttpRequestException("Unexpected end of request content.")];

    [Theory]
    [MemberData(nameof(Known))]
    public async Task Failures_of_files_and_closed_repositories_become_problems(Exception exception, int status, string kind)
    {
        (await HandleAsync(exception)).ShouldBeTrue();

        _written.ShouldNotBeNull().ProblemDetails.Status.ShouldBe(status);
        _written.HttpContext.Response.StatusCode.ShouldBe(status);
        _written.ProblemDetails.Type.ShouldNotBeNull().ShouldEndWith("/" + kind);
    }

    [Fact]
    public async Task Files_that_stop_a_write_are_listed()
    {
        string[] paths = ["a.txt", "b/c.txt"];
        Exception[] thrown =
        [
            new FilesHeldException(paths),
            new NamesTooLongException(paths),
            new FilesInTheWayException(paths),
            new LocalChangesInTheWayException(paths, areStaged: true),
            new MarkedFilesChangedException(paths),
            new RenamedInCaseException([.. paths.Select(path => new RenamedInCaseFile(path, path.ToUpperInvariant()))], isStashKept: false),
        ];
        foreach (var exception in thrown)
        {
            await HandleAsync(exception);

            _written.ShouldNotBeNull().ProblemDetails.Extensions["paths"].ShouldBe(paths);
        }
    }

    [Fact]
    public async Task A_failed_signature_comes_with_advice()
    {
        await HandleAsync(new CommitRefusedException("error: gpg failed to sign the data"));
        _written.ShouldNotBeNull().ProblemDetails.Detail.ShouldNotBeNull().ShouldEndWith(SigningFailure.Advice);

        await HandleAsync(new CommitRefusedException("a hook said no"));
        _written.ShouldNotBeNull().ProblemDetails.Detail.ShouldBe("git did not commit.");
    }

    [Theory]
    [InlineData("ssh: Could not resolve hostname server.example: Name or service not known", "Remote not reachable", RemoteConnection.Advice)]
    [InlineData("error: unable to sign: gpg failed to sign the data", "git refused the change", SigningFailure.Advice)]
    [InlineData("fatal: something else", "git refused the change", "fatal: something else")]
    [InlineData("", "git refused the change", "git did not say why.")]
    public async Task A_refusal_explains_what_git_leaves_out(string output, string title, string detail)
    {
        await HandleAsync(new GitRefusedException(output, new GitCommandFailedException("git fetch", 128, output)));

        var problem = _written.ShouldNotBeNull().ProblemDetails;
        problem.Title.ShouldBe(title);
        problem.Detail.ShouldBe(detail);
        problem.Extensions["output"].ShouldBe(output);
    }

    [Fact]
    public async Task An_invalid_argument_is_explained_without_its_parameter()
    {
        ArgumentException[] thrown =
        [
            new("There is no tag 'v1'.", "name"),
            new ArgumentOutOfRangeException("port", 70_000, "There is no tag 'v1'."),
            new("There is no tag 'v1'."),
        ];
        foreach (var exception in thrown)
        {
            await HandleAsync(exception);

            _written.ShouldNotBeNull().ProblemDetails.Detail.ShouldBe("There is no tag 'v1'.");
        }
    }

    [Theory]
    [MemberData(nameof(Unknown))]
    public async Task Other_failures_are_left_to_the_framework(Exception exception)
    {
        (await HandleAsync(exception)).ShouldBeFalse();

        _written.ShouldBeNull();
    }

    private ValueTask<bool> HandleAsync(Exception exception) =>
        new GitExceptionHandler(_problems, NullLogger<GitExceptionHandler>.Instance)
            .TryHandleAsync(new DefaultHttpContext(), exception, TestContext.Current.CancellationToken);
}
