using System.Text;
using Burl.Core.Files;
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
    /// <param name="side">Working tree, index, side of a conflict or revision.</param>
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

        // working-tree-encoding describes the file on disk only: git stores such files as UTF-8 in the repository.
        Task<Encoding?> ReadDeclaredEncodingAsync() => side.Kind == FileSideKind.WorkingTree && requested is null && ImageType(path) is null
            ? GetWorkingTreeEncodingAsync(repository, path, cancellationToken)
            : Task.FromResult<Encoding?>(null);

        // A server is asked for the file and its attribute at once, which saves a round trip.
        var declared = repository.IsRemote ? ReadDeclaredEncodingAsync() : null;
        var read = side.Kind == FileSideKind.WorkingTree
            ? ReadWorkingTreeAsync(repository, path, limit, cancellationToken)
            : ReadObjectAsync(repository, side.ObjectName(path), limit, cancellationToken);
        await Task.WhenAll(read, declared ?? Task.CompletedTask);
        var raw = read.Result;
        if (raw.Content is not { } bytes)
        {
            return raw.Result!;
        }

        LfsPointer? lfs = null;
        if (LfsPointerParser.TryParse(bytes, out var pointer))
        {
            lfs = pointer;
            var stored = await repository.Files.ReadAsync(LfsPointerParser.LocalObjectPath(repository.Files, repository.CommonDirectory, pointer), limit, cancellationToken);
            if (!stored.Exists)
            {
                return new FileContent(ContentKind.LfsObjectMissing, pointer.Size, Lfs: pointer);
            }

            if (stored.Content is null)
            {
                return new FileContent(ContentKind.TooLarge, pointer.Size, Lfs: pointer);
            }

            bytes = stored.Content;
        }

        var attribute = lfs is null ? await (declared ?? ReadDeclaredEncodingAsync()) : null;
        var content = Describe(bytes, path, requested, attribute) with { Lfs = lfs };
        return content.Kind == ContentKind.Text && side.Kind == FileSideKind.WorkingTree && lfs is null && !raw.IsSymbolicLink
            ? content with
            {
                ContentHash = Content.ContentHash.Of(bytes),
                IsLossy = !TextDecoding.RoundTrips(bytes, TextDecoding.GetEncoding(content.Encoding!)),
            }
            : content;
    }

    /// <summary>Reads a file on this computer that belongs to no repository, or is taken out of one.</summary>
    /// <param name="file">Absolute path.</param>
    /// <param name="full">Load content above <see cref="ContentOptions.MaxInlineBytes"/> (up to <see cref="GitOptions.MaxObjectBytes"/>).</param>
    /// <param name="encoding">Web name of an encoding the user picked, or <see langword="null"/> to detect it.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="ArgumentException">The encoding is unknown.</exception>
    public async Task<FileContent> ReadFileAsync(string file, bool full, string? encoding, CancellationToken cancellationToken)
    {
        var requested = encoding is null ? null : TextDecoding.GetEncoding(encoding);
        await using var stream = SharedFileReader.TryOpen(file);
        if (stream is null)
        {
            return new FileContent(ContentKind.Missing, 0);
        }

        var limit = full ? gitOptions.Value.MaxObjectBytes : contentOptions.Value.MaxInlineBytes;
        return await SharedFileReader.ReadToEndAsync(stream, limit, cancellationToken) is { } bytes
            ? Describe(bytes, file, requested, attribute: null)
            : new FileContent(ContentKind.TooLarge, stream.Length);
    }

    private static string? ImageType(string path) => ImageTypes.GetValueOrDefault(Path.GetExtension(path));

    /// <summary>An image by its name, else binary or decoded text.</summary>
    private FileContent Describe(byte[] bytes, string path, Encoding? requested, Encoding? attribute)
    {
        if (ImageType(path) is { } mediaType)
        {
            return new FileContent(ContentKind.Image, bytes.Length, ImageBase64: Convert.ToBase64String(bytes), MediaType: mediaType);
        }

        // A chosen or declared encoding explains NUL bytes (UTF-16 without a byte order mark).
        if (requested is null && attribute is null && TextDecoding.IsBinary(bytes))
        {
            return new FileContent(ContentKind.Binary, bytes.Length);
        }

        var decoded = TextDecoding.Decode(bytes, requested, attribute, TextDecoding.ResolveFallback(contentOptions.Value.FallbackEncoding));
        return new FileContent(
            ContentKind.Text,
            bytes.Length,
            Text: decoded.Text,
            Encoding: decoded.Encoding.WebName,
            HasByteOrderMark: decoded.HasByteOrderMark,
            EncodingSource: decoded.Source);
    }

    private static async Task<RawContent> ReadWorkingTreeAsync(RepositoryContext repository, string path, int limit, CancellationToken cancellationToken)
    {
        if (repository.WorkingTree is null)
        {
            throw new ArgumentException("A bare repository has no working tree.");
        }

        var entry = await repository.Files.ReadWorkingTreeAsync(repository.WorkingTree, path, limit, cancellationToken);
        return entry.Kind switch
        {
            WorkingTreeEntryKind.SymbolicLink => new RawContent(entry.Content, null, IsSymbolicLink: true),
            WorkingTreeEntryKind.File => new RawContent(entry.Content, null),
            WorkingTreeEntryKind.TooLarge => new RawContent(null, new FileContent(ContentKind.TooLarge, entry.Size)),

            // Opening a FIFO would block; git does not track such files either.
            WorkingTreeEntryKind.Other => throw new InvalidRepositoryPathException($"The path '{path}' is not allowed: it is not a regular file."),
            _ => new RawContent(null, new FileContent(ContentKind.Missing, 0)),
        };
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
