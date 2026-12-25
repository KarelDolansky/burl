using System.Diagnostics;
using Burl.Core.Git;
using Burl.Testing;
using Microsoft.Extensions.Logging.Abstractions;

namespace Burl.Core.Tests.Git;

public sealed class GitProcessRunnerTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly RecordingRunner _runner = new();

    public void Dispose() => _repository.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task RunAsync_ClosesThePipesOfARead()
    {
        await _runner.RunAsync(new GitRequest(_repository.Path, "status", "--porcelain=v2"), Token);

        await _runner.ShouldHaveClosedItsPipesAsync();
    }

    [Fact]
    public async Task RunAsync_ClosesThePipesOfAWrite()
    {
        _repository.WriteFile("a.txt", "a\n");
        _repository.Commit("Add a");
        _repository.Git("branch", "topic");

        await _runner.RunAsync(new GitRequest(_repository.Path, "switch", "--quiet", "--no-guess", "topic") { Writes = true }, Token);

        await _runner.ShouldHaveClosedItsPipesAsync();
    }

    [Fact]
    public async Task RunAsync_ClosesThePipesOfAFailedCommand()
    {
        await Should.ThrowAsync<GitCommandFailedException>(() =>
            _runner.RunAsync(new GitRequest(_repository.Path, "rev-parse", "--verify", "no-such-name"), Token));

        await _runner.ShouldHaveClosedItsPipesAsync();
    }

    [Fact]
    public async Task RunInteractiveAsync_ClosesThePipesOfAStoppedSession()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);

        await Should.ThrowAsync<OperationCanceledException>(() => _runner.RunInteractiveAsync(
            new GitRequest(_repository.Path, "cat-file", "--batch"),
            async (_, _, cancellationToken) =>
            {
                await stop.CancelAsync();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            },
            stop.Token));

        await _runner.ShouldHaveClosedItsPipesAsync();
    }

    private sealed class RecordingRunner() : GitProcessRunner(new GitOptions(), NullLogger.Instance)
    {
        private Stream? _input;
        private Stream? _output;
        private Stream? _errors;

        public async Task ShouldHaveClosedItsPipesAsync()
        {
            var buffer = new byte[1];
            await Should.ThrowAsync<ObjectDisposedException>(() => _input.ShouldNotBeNull().WriteAsync(buffer, 0, 1, Token));
            await Should.ThrowAsync<ObjectDisposedException>(() => _output.ShouldNotBeNull().ReadAsync(buffer, 0, 1, Token));
            await Should.ThrowAsync<ObjectDisposedException>(() => _errors.ShouldNotBeNull().ReadAsync(buffer, 0, 1, Token));
        }

        protected override Process Start(GitRequest request)
        {
            var info = new ProcessStartInfo("git")
            {
                WorkingDirectory = request.WorkingDirectory,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var argument in GitCommandLine.Arguments(request, OperatingSystem.IsWindows()))
            {
                info.ArgumentList.Add(argument);
            }

            var process = Process.Start(info) ?? throw new InvalidOperationException("git did not start.");
            _input = process.StandardInput.BaseStream;
            _output = process.StandardOutput.BaseStream;
            _errors = process.StandardError.BaseStream;
            return process;
        }
    }
}
