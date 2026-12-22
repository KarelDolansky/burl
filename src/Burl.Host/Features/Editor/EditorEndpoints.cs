using Burl.Core.Repositories;
using Burl.Core.Writing;
using Burl.Host.Editor;
using Burl.Host.Features.Settings;
using Burl.Host.Hosting;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Burl.Host.Features.Editor;

internal static class EditorEndpoints
{
    public static IEndpointRouteBuilder MapEditorEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/editor", GetEditorAsync)
            .WithTags("Editor")
            .WithName("GetEditor")
            .WithDescription("The editor files open in, how it was found, and which known editors are installed.");

        app.MapPost("/api/editor/test", TestAsync)
            .WithTags("Editor")
            .WithName("TestEditor")
            .WithDescription("Opens a sample file at line 3 in the external editor of the saved settings.");

        app.MapPost("/api/repos/{repoId}/open-in-editor", OpenAsync)
            .WithTags("Editor")
            .WithName("OpenInEditor")
            .WithDescription("Opens a working-tree file at a line in the external editor.");

        app.MapPost("/api/repos/{repoId}/open-folder", OpenFolder)
            .WithTags("Editor")
            .WithName("OpenContainingFolder")
            .WithDescription("Opens the folder that contains a working-tree file or directory in the system file manager.");

        return app;
    }

    private static async Task<EditorInfo> GetEditorAsync(SettingsStore store, EditorResolver resolver, CancellationToken cancellationToken)
    {
        var settings = (await store.GetAsync(cancellationToken)).Editor;
        var editor = resolver.Resolve(settings);
        var terminal = resolver.ResolveTerminal(settings);
        return new EditorInfo(
            editor.Name,
            editor.Source,
            editor.SupportsLine,
            editor.IsTerminal,
            editor.Problem,
            new TerminalInfo(terminal.Name, terminal.Problem),
            [.. EditorPresets.All.Select(preset => new EditorPresetInfo(preset.Id, preset.Name, preset.IsTerminal, resolver.Locate(preset) is not null))]);
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> TestAsync(
        AppPaths paths,
        SettingsStore store,
        ExternalEditor editor,
        CancellationToken cancellationToken)
    {
        var file = paths.EditorTestFile;
        var directory = Path.GetDirectoryName(file)!;
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(
            file,
            "Burl opened this file to test the external editor.\n\nThe cursor should be on this line.\n",
            cancellationToken);
        return Launch(editor, (await store.GetAsync(cancellationToken)).Editor, directory, file, line: 3);
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> OpenAsync(
        string repoId,
        OpenInEditorRequest request,
        RepositoryRegistry registry,
        SettingsStore store,
        ExternalEditor editor,
        CancellationToken cancellationToken)
    {
        var repository = registry.Get(repoId);
        NotOnThisComputerException.ThrowIfRemote(repository);
        if (repository.WorkingTree is null)
        {
            throw new ArgumentException("A bare repository has no working tree.");
        }

        var file = RepositoryPath.ResolveInWorkingTree(repository.WorkingTree, request.Path);
        if (!File.Exists(file))
        {
            return Problem(StatusCodes.Status404NotFound, "file-not-found", "File not found", $"'{request.Path}' is not in the working tree.");
        }

        return Launch(editor, (await store.GetAsync(cancellationToken)).Editor, repository.WorkingTree, file, request.Line ?? 1);
    }

    private static Results<NoContent, ProblemHttpResult> Launch(ExternalEditor editor, EditorSettings settings, string workingDirectory, string file, int line)
    {
        try
        {
            editor.Open(settings, workingDirectory, file, line);
            return TypedResults.NoContent();
        }
        catch (EditorLaunchException e)
        {
            return e.Kind == EditorFailureKind.Refused
                ? Problem(StatusCodes.Status422UnprocessableEntity, "editor-refused", "Not opened", e.Message)
                : Problem(StatusCodes.Status422UnprocessableEntity, "editor-unavailable", "No usable editor", e.Message);
        }
    }

    private static Results<NoContent, ProblemHttpResult> OpenFolder(
        string repoId,
        OpenFolderRequest request,
        RepositoryRegistry registry,
        FolderOpener opener)
    {
        var repository = registry.Get(repoId);
        NotOnThisComputerException.ThrowIfRemote(repository);
        if (repository.WorkingTree is null)
        {
            throw new ArgumentException("A bare repository has no working tree.");
        }

        var entry = RepositoryPath.ResolveInWorkingTree(repository.WorkingTree, request.Path);
        if (!File.Exists(entry) && !Directory.Exists(entry))
        {
            return Problem(StatusCodes.Status404NotFound, "file-not-found", "File not found", $"'{request.Path}' is not in the working tree.");
        }

        try
        {
            opener.Open(Path.GetDirectoryName(entry)!);
            return TypedResults.NoContent();
        }
        catch (EditorLaunchException e)
        {
            return Problem(StatusCodes.Status422UnprocessableEntity, "folder-not-opened", "Folder not opened", e.Message);
        }
    }

    private static ProblemHttpResult Problem(int status, string type, string title, string detail) =>
        TypedResults.Problem(statusCode: status, title: title, detail: detail, type: ProblemTypes.Base + type);
}

/// <param name="Path">Repository-relative path of a working-tree file.</param>
/// <param name="Line">1-based line to show; the first line when omitted.</param>
public sealed record OpenInEditorRequest(string Path, int? Line);

/// <param name="Path">Repository-relative path of a working-tree file or directory; the folder that contains it opens.</param>
public sealed record OpenFolderRequest(string Path);

/// <summary>The editor files open in.</summary>
/// <param name="Name">Editor name.</param>
/// <param name="Source">Which resolution step chose it.</param>
/// <param name="SupportsLine">Files open at the requested line.</param>
/// <param name="IsTerminal">Runs inside the terminal emulator.</param>
/// <param name="Problem">Why it cannot be used; <see langword="null"/> when it can.</param>
/// <param name="Terminal">The terminal emulator for terminal editors.</param>
/// <param name="Presets">Known editors and whether each is installed.</param>
public sealed record EditorInfo(
    string Name,
    EditorSource Source,
    bool SupportsLine,
    bool IsTerminal,
    string? Problem,
    TerminalInfo Terminal,
    IReadOnlyList<EditorPresetInfo> Presets);

/// <param name="Name">Terminal name.</param>
/// <param name="Problem">Why no terminal can be used; <see langword="null"/> when one can.</param>
public sealed record TerminalInfo(string Name, string? Problem);

/// <param name="Id">Value of the preset setting.</param>
/// <param name="Name">Editor name.</param>
/// <param name="IsTerminal">Runs inside the terminal emulator.</param>
/// <param name="Installed">Found on this machine.</param>
public sealed record EditorPresetInfo(string Id, string Name, bool IsTerminal, bool Installed);
