using System.Diagnostics;
using Burl.Core.Content;
using Burl.Core.Git;
using Burl.Core.Repositories;
using Burl.Testing;
using Microsoft.Extensions.Options;

namespace Burl.Core.Tests.Repositories;

/// <summary>scripts/make-fixture-repo.sh builds the repository that manual and end-to-end tests use.</summary>
public sealed class FixtureRepositoryScriptTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("burl-fixture-");

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_directory.FullName, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        _directory.Delete(recursive: true);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task BuildsTheSameHistoryEveryTimeWithChangesToShow()
    {
        var first = Run("first");
        var second = Run("second");
        await using var context = await Infrastructure.Repositories.OpenAsync(first);

        var summary = await StatusService.GetSummaryAsync(context, Token);

        GitCli.Expect(first, null, "rev-parse", "HEAD").ShouldBe(GitCli.Expect(second, null, "rev-parse", "HEAD"));
        GitCli.Expect(first, null, "tag", "--list").Split('\n', StringSplitOptions.RemoveEmptyEntries).ShouldBe(["v0.1.0", "v1.0.0"]);
        summary.Branch.Head.ShouldBe("main");
        summary.Operation.ShouldBeNull();
        summary.Changes.ShouldBe(new ChangeCounts(Staged: 2, Unstaged: 2, Untracked: 1, Conflicted: 0));
    }

    [Fact]
    public async Task ContainsEveryKindOfContent()
    {
        var path = Run("content");
        await using var context = await Infrastructure.Repositories.OpenAsync(path);
        var reader = new FileContentReader(Options.Create(new ContentOptions { FallbackEncoding = "windows-1250" }), Options.Create(new GitOptions()));

        async Task<FileContent> ReadAsync(string file) => await reader.ReadAsync(context, FileSide.Parse("HEAD"), file, full: false, encoding: null, Token);

        (await ReadAsync("encodings/windows-1250.txt")).Text.ShouldStartWith("Příliš žluťoučký kůň");
        (await ReadAsync("encodings/utf-16.txt")).EncodingSource.ShouldBe(EncodingSource.ByteOrderMark);
        (await ReadAsync("encodings/crlf.txt")).Text.ShouldBe("Line one\r\nLine two\r\n");
        (await ReadAsync("images/pixel.png")).Kind.ShouldBe(ContentKind.Image);
        (await ReadAsync("bin/data.bin")).Kind.ShouldBe(ContentKind.Binary);
        (await ReadAsync("guide-link")).Text.ShouldBe("docs/guide.md");
        (await ReadAsync("docs/příliš žluťoučký kůň.md")).Kind.ShouldBe(ContentKind.Text);
        (await ReadAsync("src/helpers.ts")).Kind.ShouldBe(ContentKind.Text);
        (await ReadAsync("docs/obsolete.md")).Kind.ShouldBe(ContentKind.Missing);
    }

    [Fact]
    public async Task ConflictOptionLeavesAMergeInProgress()
    {
        var path = Run("conflict", "--conflict");
        await using var context = await Infrastructure.Repositories.OpenAsync(path);

        var summary = await StatusService.GetSummaryAsync(context, Token);

        summary.Operation.ShouldBe(OperationInProgress.Merge);
        summary.Changes.Conflicted.ShouldBe(1);
    }

    [Fact]
    public void RefusesANonEmptyDirectory()
    {
        var path = Run("existing");

        RunScript(path).ExitCode.ShouldBe(1);
    }

    private string Run(string name, params string[] options)
    {
        var path = Path.Combine(_directory.FullName, name);
        var result = RunScript(path, options);
        result.ExitCode.ShouldBe(0, result.StandardError);
        return path;
    }

    private static GitCliResult RunScript(string target, params string[] options)
    {
        var info = new ProcessStartInfo(Bash())
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        info.ArgumentList.Add(Path.Combine(RepositoryRoot(), "scripts", "make-fixture-repo.sh"));
        info.ArgumentList.Add(target);
        foreach (var option in options)
        {
            info.ArgumentList.Add(option);
        }

        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        return new GitCliResult(process.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
    }

    /// <summary>On Windows the bash of Git for Windows; the one on PATH can be WSL's.</summary>
    private static string Bash()
    {
        if (!OperatingSystem.IsWindows())
        {
            return "bash";
        }

        var execPath = GitCli.Expect(Path.GetTempPath(), null, "--exec-path").Trim();
        var gitRoot = Path.GetFullPath(Path.Combine(execPath, "..", "..", ".."));
        return Path.Combine(gitRoot, "bin", "bash.exe");
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Burl.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Burl.slnx not found above the test directory.");
    }
}
