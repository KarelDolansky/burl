using Burl.Core.Content;
using Burl.Core.Diff;
using Burl.Core.Models;
using Burl.Core.Repositories;
using Burl.Core.Storage;
using Burl.Core.Trust;
using Burl.Core.Watching;
using Burl.Core.Writing;
using Burl.Host.Features.Settings;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Burl.Host.Features.Repositories;

internal static class RepositoryEndpoints
{
    public static IEndpointRouteBuilder MapRepositoryEndpoints(this IEndpointRouteBuilder app)
    {
        var repos = app.MapGroup("/api/repos").WithTags("Repositories");

        repos.MapGet("/", (RepositoryRegistry registry) =>
                registry.List().Select(repository => RepositoryInfo.From(repository.Id, repository.Context)).ToList())
            .WithName("ListRepositories")
            .WithDescription("The repositories open in this session, in the order they were opened unless they were put in another one.");

        repos.MapPut("/order", (OrderRepositoriesRequest request, RepositoryRegistry registry) =>
            {
                registry.Reorder(request.RepoIds);
                return TypedResults.NoContent();
            })
            .WithName("OrderRepositories")
            .WithDescription("Puts the open repositories in the given order, which is that of the tabs. Those that are not named keep their places, and ids that are not open any more do not count.");

        repos.MapPost("/open", OpenAsync).WithName("OpenRepository");

        var repo = repos.MapGroup("/{repoId}");

        repo.MapGet("/status", GetStatusAsync)
            .WithName("GetRepositoryStatus")
            .WithDescription("Branch, operation in progress and changes. A bare repository has no changes. 409 head-unreadable with the branch when git cannot read the last commit, as after a power failure, or takes the branch for one without commits, also because it has the branch under a name in other letter case (stored), and 409 index-damaged, as from every endpoint that needs the index, when git cannot read that file.");

        repo.MapGet("/untracked", (string repoId, string dir, RepositoryRegistry registry, CancellationToken cancellationToken) =>
                FileListService.ListUntrackedAsync(registry.Get(repoId), dir, cancellationToken))
            .WithName("GetUntrackedFiles")
            .WithDescription("Untracked, not ignored files below a collapsed untracked directory, recursively.");

        repo.MapGet("/files", (string repoId, RepositoryRegistry registry, CancellationToken cancellationToken) =>
                FileListService.ListTrackedAsync(registry.Get(repoId), cancellationToken))
            .WithName("GetTrackedFiles")
            .WithDescription("All tracked paths, streamed while git lists them.");

        repo.MapGet("/file", ReadFileAsync).WithName("GetFileContent");
        repo.MapPut("/file", SaveFileAsync)
            .WithName("SaveFile")
            .WithDescription("Saves a working-tree file edited in the diff viewer, after the writes that may change files; 409 when it changed on disk since baseHash.");

        repo.MapGet("/diff/hunks", GetHunksAsync).WithName("GetDiffHunks");

        repo.MapPost("/diff/hunks-for-buffer", GetBufferHunksAsync)
            .WithName("GetBufferHunks")
            .WithDescription("Hunks of an unsaved buffer against the index or a revision, with git's diff algorithm.");

        repo.MapPost("/diff/hunks-for-texts", GetTextHunksAsync)
            .WithName("GetTextHunks")
            .WithDescription("Hunks between two unsaved texts, with git's diff algorithm (merging an edit with the file on disk).");

        repo.MapPost("/diff/files", GetChangedFilesAsync)
            .WithName("GetChangedFiles")
            .WithDescription("Files that differ between two sides (renames detected, untracked files not included). A POST because a list of paths can exceed the length of a URL.");

        repo.MapGet("/trust", (string repoId, RepositoryRegistry registry) => TrustInfo.From(registry.Get(repoId)))
            .WithName("GetRepositoryTrust");
        repo.MapPut("/trust", TrustAsync).WithName("TrustRepository");
        repo.MapDelete("/trust", RevokeTrustAsync).WithName("RevokeRepositoryTrust");

        repo.MapDelete("/", async (string repoId, RepositoryRegistry registry, RepositoryWatchers watchers) =>
            {
                await watchers.StopAsync(repoId);
                await registry.CloseAsync(repoId);
                return TypedResults.NoContent();
            })
            .WithName("CloseRepository")
            .WithMetadata(new WorksWithoutRepositoryAttribute());

        return app;
    }

    private static async Task<Ok<RepositoryInfo>> OpenAsync(
        OpenRepositoryRequest request,
        RepositoryRegistry registry,
        RepositoryWatchers watchers,
        SettingsStore settings,
        CancellationToken cancellationToken)
    {
        var opened = await registry.OpenAsync(request.Path, cancellationToken);
        watchers.WarmUp(opened.Id);
        await settings.AddRecentAsync(opened.Context.Location, cancellationToken);
        return TypedResults.Ok(RepositoryInfo.From(opened.Id, opened.Context));
    }

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="writer">Tells a merge that runs now, which brings the changes back itself, from one that was stopped.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static async Task<RepositoryStatus> GetStatusAsync(string repoId, RepositoryRegistry registry, RepositoryWriter writer, CancellationToken cancellationToken)
    {
        var repository = registry.Get(repoId);
        var isMerging = writer.IsChangingFiles(repository);
        var status = await StatusService.GetStatusAsync(repository, cancellationToken);
        return isMerging || writer.IsChangingFiles(repository) ? status with { LeftStash = null } : status;
    }

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="rev"><c>worktree</c>, <c>index</c>, <c>conflict:base</c>, <c>conflict:head</c> or <c>conflict:incoming</c> (a conflicted path's versions), or a revision.</param>
    /// <param name="path">Repository-relative path with forward slashes.</param>
    /// <param name="full">Load a file above the inline size limit.</param>
    /// <param name="encoding">Decode with this encoding (web name) instead of detecting it.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="reader">Reads file versions.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static Task<FileContent> ReadFileAsync(
        string repoId,
        string rev,
        string path,
        bool? full,
        string? encoding,
        RepositoryRegistry registry,
        FileContentReader reader,
        CancellationToken cancellationToken) =>
        reader.ReadAsync(registry.Get(repoId), FileSide.Parse(rev), path, full ?? false, encoding, cancellationToken);

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="path">Repository-relative path of the working-tree file.</param>
    /// <param name="request">The edited text and how to write it.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="writer">Keeps the save apart from git's changes of files.</param>
    /// <param name="temp">Scratch files of the comparison with the text on disk.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static Task<FileSaveResult> SaveFileAsync(
        string repoId,
        string path,
        FileSaveRequest request,
        RepositoryRegistry registry,
        RepositoryWriter writer,
        SessionTempDirectory temp,
        CancellationToken cancellationToken) =>
        WorkingTreeFileWriter.SaveAsync(writer, temp, registry.Get(repoId), path, request, cancellationToken);

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="request">The buffer and the side to compare it with.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="service">Compares buffers.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static Task<FileHunks> GetBufferHunksAsync(
        string repoId,
        BufferHunksRequest request,
        RepositoryRegistry registry,
        BufferDiffService service,
        CancellationToken cancellationToken) =>
        service.GetHunksAsync(
            registry.Get(repoId),
            new BufferDiffRequest(FileSide.Parse(request.From), request.Path, request.OldPath, request.Content, request.Whitespace ?? WhitespaceMode.None, request.Encoding),
            cancellationToken);

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="request">The texts to compare.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="service">Compares buffers.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static Task<FileHunks> GetTextHunksAsync(
        string repoId,
        TextHunksRequest request,
        RepositoryRegistry registry,
        BufferDiffService service,
        CancellationToken cancellationToken) =>
        service.GetHunksAsync(
            registry.Get(repoId),
            new TextDiffRequest(request.OldContent, request.NewContent, request.Whitespace ?? WhitespaceMode.None),
            cancellationToken);

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="request">The sides and the paths.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static Task<IReadOnlyList<ChangedFile>> GetChangedFilesAsync(
        string repoId,
        ChangedFilesRequest request,
        RepositoryRegistry registry,
        CancellationToken cancellationToken) =>
        DiffService.GetChangedFilesAsync(registry.Get(repoId), FileSide.Parse(request.From), FileSide.Parse(request.To), request.Paths ?? [], cancellationToken);

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="from">Old side: <c>worktree</c>, <c>index</c> or a revision.</param>
    /// <param name="to">New side: <c>worktree</c>, <c>index</c> or a revision.</param>
    /// <param name="path">Path on the new side.</param>
    /// <param name="oldPath">Path on the old side of a rename.</param>
    /// <param name="whitespace">Which whitespace changes to ignore.</param>
    /// <param name="full">Whether files above the inline size limit are shown; only files whose stored form git compares instead are read for it.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="service">Compares files as shown.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static Task<FileHunks> GetHunksAsync(
        string repoId,
        string from,
        string to,
        string path,
        string? oldPath,
        WhitespaceMode? whitespace,
        bool? full,
        RepositoryRegistry registry,
        ShownDiffService service,
        CancellationToken cancellationToken) =>
        service.GetHunksAsync(
            registry.Get(repoId),
            FileSide.Parse(from),
            FileSide.Parse(to),
            path,
            oldPath,
            whitespace ?? WhitespaceMode.None,
            full ?? false,
            cancellationToken);

    private static async Task<TrustInfo> TrustAsync(string repoId, RepositoryRegistry registry, IRepositoryTrustStore store, CancellationToken cancellationToken)
    {
        await store.TrustAsync(registry.Get(repoId).Location, cancellationToken);
        return TrustInfo.From(await registry.ReopenAsync(repoId, cancellationToken));
    }

    private static async Task<TrustInfo> RevokeTrustAsync(string repoId, RepositoryRegistry registry, IRepositoryTrustStore store, CancellationToken cancellationToken)
    {
        await store.RevokeAsync(registry.Get(repoId).Location, cancellationToken);
        return TrustInfo.From(await registry.ReopenAsync(repoId, cancellationToken));
    }
}

/// <param name="Path">A directory or file inside the repository.</param>
public sealed record OpenRepositoryRequest(string Path);

/// <param name="RepoIds">Ids of open repositories, from the first tab to the last.</param>
public sealed record OrderRepositoriesRequest(IReadOnlyList<string> RepoIds);

/// <param name="From">Old side: <c>worktree</c>, <c>index</c> or a revision.</param>
/// <param name="To">New side: <c>worktree</c>, <c>index</c> or a revision.</param>
/// <param name="Paths">Limit to these repository-relative paths; all files when absent.</param>
public sealed record ChangedFilesRequest(string From, string To, IReadOnlyList<string>? Paths);

/// <param name="From">Old side: <c>index</c> or a revision.</param>
/// <param name="Path">Repository-relative path of the edited working-tree file.</param>
/// <param name="OldPath">Path on the old side of a rename.</param>
/// <param name="Content">The unsaved text.</param>
/// <param name="Whitespace">Which whitespace changes to ignore; none when absent.</param>
/// <param name="Encoding">Encoding the old side is shown with (web name); detected when absent.</param>
public sealed record BufferHunksRequest(string From, string Path, string? OldPath, string Content, WhitespaceMode? Whitespace, string? Encoding);

/// <param name="OldContent">Old side.</param>
/// <param name="NewContent">New side.</param>
/// <param name="Whitespace">Which whitespace changes to ignore; none when absent.</param>
public sealed record TextHunksRequest(string OldContent, string NewContent, WhitespaceMode? Whitespace);

/// <summary>An open repository.</summary>
/// <param name="Id">Id for all other repository endpoints.</param>
/// <param name="WorkingTree">Top-level directory of the working tree; <see langword="null"/> for a bare repository.</param>
/// <param name="GitDirectory">Absolute git directory.</param>
/// <param name="IsBare">The repository has no working tree.</param>
/// <param name="IsPartialClone">Objects may be missing locally; they are shown as not downloaded.</param>
/// <param name="Trust">Whether commands from the repository's config run.</param>
/// <param name="Location">The path, or the ssh:// URL of a repository on a server; opening it again opens the same repository.</param>
/// <param name="Remote">The server (<c>[user@]host[:port]</c>, an IPv6 address in brackets) of a repository opened over SSH, which Burl only reads; <c>ssh://</c>, the server and an absolute path on it form a location. Null for a local repository.</param>
/// <param name="KeepsReflog">git notes where HEAD and the branches were, so commits that leave their branch can be found for a while.</param>
public sealed record RepositoryInfo(string Id, string? WorkingTree, string GitDirectory, bool IsBare, bool IsPartialClone, TrustInfo Trust, string Location, string? Remote, bool KeepsReflog)
{
    internal static RepositoryInfo From(string id, RepositoryContext context) =>
        new(id, context.WorkingTree, context.GitDirectory, context.IsBare, context.IsPartialClone, TrustInfo.From(context), context.Location, context.Remote?.ToString(), context.KeepsReflog);
}

/// <summary>Commands the repository's own config defines, and whether the user trusted it.</summary>
/// <param name="IsTrusted">The user trusted the repository; its commands run.</param>
/// <param name="IsRestricted">Commands are defined and neutralised (restricted mode).</param>
/// <param name="CommandSettings">The command-bearing settings from the repository's config.</param>
/// <param name="AllowsWrites">Burl may change the repository (stage, commit, …): it is local, and trusted or defines no programs.</param>
/// <param name="WriteCommandSettings">Programs only write operations run: hooks and merge drivers.</param>
public sealed record TrustInfo(
    bool IsTrusted,
    bool IsRestricted,
    IReadOnlyList<CommandSetting> CommandSettings,
    bool AllowsWrites,
    IReadOnlyList<CommandSetting> WriteCommandSettings)
{
    internal static TrustInfo From(RepositoryContext context) =>
        new(context.Trust.IsTrusted, context.Trust.IsRestricted, context.Trust.CommandSettings, !context.IsRemote && context.Trust.AllowsWrites, context.Trust.WriteCommandSettings);
}
