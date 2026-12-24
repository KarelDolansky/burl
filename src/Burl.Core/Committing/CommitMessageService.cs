using System.Text;
using Burl.Core.Files;
using Burl.Core.Git;
using Burl.Core.Parsing;
using Burl.Core.Repositories;

namespace Burl.Core.Committing;

/// <summary>What helps to write a commit message.</summary>
/// <param name="Template">The text of <c>commit.template</c> without comment lines; null when there is none.</param>
/// <param name="Recent">Messages of the last commits on the current branch without merges, newest first, each once.</param>
public sealed record CommitMessageHelp(string? Template, IReadOnlyList<string> Recent);

/// <summary>Reads the commit template and the recent messages of a repository.</summary>
public static class CommitMessageService
{
    private const int RecentCommits = 20;
    private const long MaxTemplateBytes = 64 * 1024;
    private const string DefaultCommentPrefix = "#";

    public static async Task<CommitMessageHelp> ReadAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        var template = ReadTemplateAsync(repository, cancellationToken);
        var recent = ReadRecentAsync(repository, cancellationToken);
        await Task.WhenAll(template, recent);
        return new CommitMessageHelp(template.Result, recent.Result);
    }

    private static async Task<IReadOnlyList<string>> ReadRecentAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        if (await RevisionService.ResolveCommitAsync(repository, "HEAD", cancellationToken) is not { } head)
        {
            return [];
        }

        var result = await repository.Runner.RunAsync(
            repository.Request("log", "-z", "--no-merges", $"--max-count={RecentCommits}", "--format=tformat:%B", head, "--"),
            cancellationToken);
        return
        [
            .. Encoding.UTF8.GetString(result.StandardOutput.Span)
                .Split('\0')
                .Select(message => message.Trim())
                .Where(message => message.Length > 0)
                .Distinct(StringComparer.Ordinal),
        ];
    }

    private static async Task<string?> ReadTemplateAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        if (repository.WorkingTree is null)
        {
            return null;
        }

        var config = await RepositoryConfig.ReadAsync(repository.Runner, repository.CommandDirectory, cancellationToken);
        var setting = config.LastOrDefault(entry => entry.Key == "commit.template");
        if (string.IsNullOrEmpty(setting?.Value))
        {
            return null;
        }

        // git expands ~ in the path.
        var path = await repository.Runner.RunAsync(
            repository.Request("config", "--get", "--type=path", "-z", "commit.template"),
            cancellationToken);
        var content = await ReadFileAsync(repository, setting, Encoding.UTF8.GetString(path.StandardOutput.Span).TrimEnd('\0'), cancellationToken);
        if (content is null)
        {
            return null;
        }

        var comment = config.LastOrDefault(entry => entry.Key is "core.commentchar" or "core.commentstring")?.Value;
        var text = WithoutComments(content, string.IsNullOrEmpty(comment) || comment == "auto" ? DefaultCommentPrefix : comment);
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    /// <summary>
    /// The template file. One named by the repository's own config must be in the working tree: a repository must not make
    /// Burl read other files, or a Windows network share, which would send the user's credentials there.
    /// </summary>
    private static async Task<string?> ReadFileAsync(RepositoryContext repository, ConfigEntry setting, string path, CancellationToken cancellationToken)
    {
        var workingTree = repository.WorkingTree!;
        var isAbsolute = path.StartsWith('/') || (!repository.IsRemote && Path.IsPathRooted(path));
        if (isAbsolute && !setting.IsRepositoryLocal)
        {
            try
            {
                var file = await repository.Files.ReadAsync(path, MaxTemplateBytes, cancellationToken);
                return file.Content is null ? null : Encoding.UTF8.GetString(file.Content);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        var root = workingTree.TrimEnd('/', '\\');
        if (isAbsolute)
        {
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (path.Length <= root.Length || !path.Replace('\\', '/').StartsWith(root.Replace('\\', '/'), comparison) || path[root.Length] is not ('/' or '\\'))
            {
                return null;
            }

            path = path[(root.Length + 1)..];
        }

        try
        {
            var entry = await repository.Files.ReadWorkingTreeAsync(workingTree, RepositoryPath.Validate(path), MaxTemplateBytes, cancellationToken);
            return entry is { Kind: WorkingTreeEntryKind.File, Content: { } content } ? Encoding.UTF8.GetString(content) : null;
        }
        catch (Exception exception) when (exception is InvalidRepositoryPathException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string WithoutComments(string text, string commentPrefix) =>
        string.Join('\n', text.TrimStart('﻿').Split('\n').Select(line => line.TrimEnd('\r')).Where(line => !line.StartsWith(commentPrefix, StringComparison.Ordinal))).TrimEnd();
}
