using System.Text;
using Burl.Core.Git;
using Burl.Core.Repositories;
using Microsoft.Extensions.Options;

namespace Burl.Core.Content;

/// <summary>
/// Reads one version of a file for display: from the working tree (disk), the index or a revision (object reader);
/// resolves Git LFS pointers from the local LFS store; recognises images and binary content; decodes text (4.8).
/// </summary>
public sealed class FileContentReader(IOptions<ContentOptions> contentOptions, IOptions<GitOptions> gitOptions)
{
    private static readonly Dictionary<string, string> ImageTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".bmp"] = "image/bmp",
        [".ico"] = "image/x-icon",
        [".avif"] = "image/avif",
    };

    /// <param name="repository">The open repository.</param>
    /// <param name="side">Working tree, index or revision.</param>
    /// <param name="path">Repository-relative path.</param>
    /// <param name="full">Load content above <see cref="ContentOptions.MaxInlineBytes"/> (up to <see cref="GitOptions.MaxObjectBytes"/>).</param>
    /// <param name="encoding">Web name of an encoding the user picked, or <see langword="null"/> to detect it.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="InvalidRepositoryPathException">The path is not allowed.</exception>
    /// <exception cref="ArgumentException">The encoding is unknown.</exception>
    public async Task<FileContent> ReadAsync(
        RepositoryContext repository,
        FileSide side,
        string path,
        bool full,
        string? encoding,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(side);
        path = RepositoryPath.Validate(path);
        var requested = encoding is null ? null : TextDecoding.GetEncoding(encoding);
        var limit = full ? gitOptions.Value.MaxObjectBytes : contentOptions.Value.MaxInlineBytes;

        var raw = side.Kind == FileSideKind.WorkingTree
            ? await ReadWorkingTreeAsync(repository, path, limit, cancellationToken)
            : await ReadObjectAsync(repository, side.ObjectName(path), limit, cancellationToken);
        if (raw.Content is not { } bytes)
        {
            return raw.Result!;
        }

        LfsPointer? lfs = null;
        if (LfsPointerParser.TryParse(bytes, out var pointer))
        {
            lfs = pointer;
            var local = LfsPointerParser.LocalObjectPath(repository.CommonDirectory, pointer);
            if (!File.Exists(local))
            {
                return new FileContent(ContentKind.LfsObjectMissing, pointer.Size, Lfs: pointer);
            }

            if (pointer.Size > limit)
            {
                return new FileContent(ContentKind.TooLarge, pointer.Size, Lfs: pointer);
            }

            bytes = await File.ReadAllBytesAsync(local, cancellationToken);
        }

        if (ImageTypes.TryGetValue(Path.GetExtension(path), out var mediaType))
        {
            return new FileContent(ContentKind.Image, bytes.Length, ImageBase64: Convert.ToBase64String(bytes), MediaType: mediaType, Lfs: lfs);
        }

        // working-tree-encoding describes the file on disk only: git stores such files as UTF-8 in the repository.
        var attribute = side.Kind == FileSideKind.WorkingTree && requested is null && lfs is null
            ? await GetWorkingTreeEncodingAsync(repository, path, cancellationToken)
            : null;

        // A chosen or declared encoding explains NUL bytes (UTF-16 without a byte order mark).
        if (requested is null && attribute is null && TextDecoding.IsBinary(bytes))
        {
            return new FileContent(ContentKind.Binary, bytes.Length, Lfs: lfs);
        }

        var fallback = TextDecoding.ResolveFallback(contentOptions.Value.FallbackEncoding);
        var decoded = TextDecoding.Decode(bytes, requested, attribute, fallback);
        return new FileContent(
            ContentKind.Text,
            bytes.Length,
            Text: decoded.Text,
            Encoding: decoded.Encoding.WebName,
            HasByteOrderMark: decoded.HasByteOrderMark,
            EncodingSource: decoded.Source,
            Lfs: lfs,
            ContentHash: side.Kind == FileSideKind.WorkingTree && lfs is null && !raw.IsSymbolicLink ? Content.ContentHash.Of(bytes) : null);
    }

    private static async Task<RawContent> ReadWorkingTreeAsync(RepositoryContext repository, string path, int limit, CancellationToken cancellationToken)
    {
        if (repository.WorkingTree is null)
        {
            throw new ArgumentException("A bare repository has no working tree.");
        }

        var location = RepositoryPath.ResolveInWorkingTree(repository.WorkingTree, path);
        var file = new FileInfo(location);
        if (file.LinkTarget is { } target)
        {
            // Like git: the content of a symlink is its target path.
            return new RawContent(Encoding.UTF8.GetBytes(target.Replace('\\', '/')), null, IsSymbolicLink: true);
        }

        if (!file.Exists)
        {
            return new RawContent(null, new FileContent(ContentKind.Missing, 0));
        }

        if (FileType.Of(location) == FileKind.Other)
        {
            // Opening a FIFO would block; git does not track such files either.
            throw new InvalidRepositoryPathException($"The path '{path}' is not allowed: it is not a regular file.");
        }

        if (file.Length > limit)
        {
            return new RawContent(null, new FileContent(ContentKind.TooLarge, file.Length));
        }

        return new RawContent(await File.ReadAllBytesAsync(location, cancellationToken), null);
    }

    private static async Task<RawContent> ReadObjectAsync(RepositoryContext repository, string objectName, int limit, CancellationToken cancellationToken)
    {
        var info = await repository.Objects.GetInfoAsync(objectName, cancellationToken);
        if (info is null && repository.IsPartialClone && await NamesAnObjectAsync(repository, objectName, cancellationToken))
        {
            return new RawContent(null, new FileContent(ContentKind.NotDownloaded, 0));
        }

        if (info is null || !info.IsBlob)
        {
            return new RawContent(null, new FileContent(ContentKind.Missing, 0));
        }

        if (info.Size > limit)
        {
            return new RawContent(null, new FileContent(ContentKind.TooLarge, info.Size));
        }

        var blob = await repository.Objects.ReadAsync(info.ObjectId, cancellationToken);
        return blob is null
            ? new RawContent(null, new FileContent(ContentKind.Missing, 0))
            : new RawContent(blob.Content.ToArray(), null);
    }

    /// <summary>The name resolves through trees that are present, so only the object itself is missing locally.</summary>
    private static async Task<bool> NamesAnObjectAsync(RepositoryContext repository, string objectName, CancellationToken cancellationToken)
    {
        var result = await repository.Runner.RunAsync(
            repository.Request("rev-parse", "--verify", "--quiet", objectName) with { SuccessExitCodes = new HashSet<int> { 0, 1, 128 } },
            cancellationToken);
        return result.ExitCode == 0;
    }

    private static async Task<Encoding?> GetWorkingTreeEncodingAsync(RepositoryContext repository, string path, CancellationToken cancellationToken)
    {
        var result = await repository.Runner.RunAsync(
            repository.Request("check-attr", "-z", "working-tree-encoding", "--", path),
            cancellationToken);
        var fields = Encoding.UTF8.GetString(result.StandardOutput.Span).Split('\0');
        var value = fields.Length >= 3 ? fields[2] : "unspecified";
        if (value is "unspecified" or "unset" or "set")
        {
            return null;
        }

        try
        {
            return TextDecoding.GetEncoding(value);
        }
        catch (ArgumentException)
        {
            // An encoding .NET does not know: detection decides, and the user can pick one.
            return null;
        }
    }

    private sealed record RawContent(byte[]? Content, FileContent? Result, bool IsSymbolicLink = false);
}
