using Burl.Core.Git;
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
        { new ObjectDisposedException(typeof(GitObjectReader).FullName), StatusCodes.Status409Conflict, "repository-closed" },
        { new UnauthorizedAccessException("Access to the path is denied."), StatusCodes.Status403Forbidden, "access-denied" },
        { new IOException("The disk is full."), StatusCodes.Status500InternalServerError, "file-access-failed" },
        { new FileNotFoundException("Could not find the file."), StatusCodes.Status500InternalServerError, "file-access-failed" },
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
