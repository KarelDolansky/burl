using System.Security.Cryptography;
using System.Text;
using Burl.Core.Content;
using Burl.Core.Git;
using Burl.Core.Repositories;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Trust;
using Burl.Testing;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Burl.Core.Tests.Content;

public sealed class FileContentReaderTests : IAsyncDisposable
{
    private const string CzechText = "Příliš žluťoučký kůň úpěl ďábelské ódy.\n";

    private readonly TestRepository _repository = TestRepository.Create();
    private RepositoryContext? _context;

    static FileContentReaderTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public async ValueTask DisposeAsync()
    {
        if (_context is not null)
        {
            await _context.DisposeAsync();
        }

        _repository.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ReadAsync_Utf8FromEverySide()
    {
        _repository.WriteFile("a.txt", "committed ž\n");
        _repository.Commit("Initial");
        _repository.WriteFile("a.txt", "staged ž\n");
        _repository.Git("add", "a.txt");
        _repository.WriteFile("a.txt", "working ž\n");

        (await ReadAsync(FileSide.Parse("HEAD"), "a.txt")).Text.ShouldBe("committed ž\n");
        (await ReadAsync(FileSide.Index, "a.txt")).Text.ShouldBe("staged ž\n");
        var working = await ReadAsync(FileSide.WorkingTree, "a.txt");
        working.Text.ShouldBe("working ž\n");
        working.Encoding.ShouldBe("utf-8");
        working.EncodingSource.ShouldBe(EncodingSource.Utf8);
        working.Kind.ShouldBe(ContentKind.Text);
    }

    [Fact]
    public async Task ReadAsync_Windows1250FallsBackToTheConfiguredEncoding()
    {
        _repository.WriteFile("legacy.txt", Encoding.GetEncoding(1250).GetBytes(CzechText));
        _repository.Commit("Legacy");

        var options = new ContentOptions { FallbackEncoding = "windows-1250" };
        var working = await ReadAsync(FileSide.WorkingTree, "legacy.txt", options);
        var committed = await ReadAsync(FileSide.Parse("HEAD"), "legacy.txt", options);

        working.Text.ShouldBe(CzechText);
        working.Encoding.ShouldBe("windows-1250");
        working.EncodingSource.ShouldBe(EncodingSource.Fallback);
        committed.Text.ShouldBe(CzechText);
    }

    [Fact]
    public async Task ReadAsync_InvalidUtf8UsesWindows1252ByDefaultOutsideWindows()
    {
        _repository.WriteFile("latin.txt", [(byte)'c', (byte)'a', (byte)'f', 0xE9, (byte)'\n']);
        _repository.Commit("Latin");

        var content = await ReadAsync(FileSide.WorkingTree, "latin.txt");

        content.EncodingSource.ShouldBe(EncodingSource.Fallback);
        if (!OperatingSystem.IsWindows())
        {
            content.Text.ShouldBe("café\n");
            content.Encoding.ShouldBe("windows-1252");
        }
    }

    [Fact]
    public async Task ReadAsync_Utf16WithByteOrderMarkIsText()
    {
        var bytes = new UnicodeEncoding(bigEndian: false, byteOrderMark: true).GetPreamble()
            .Concat(Encoding.Unicode.GetBytes(CzechText)).ToArray();
        _repository.WriteFile("unicode.txt", bytes);
        _repository.Commit("UTF-16");

        var working = await ReadAsync(FileSide.WorkingTree, "unicode.txt");
        var committed = await ReadAsync(FileSide.Parse("HEAD"), "unicode.txt");

        working.Kind.ShouldBe(ContentKind.Text);
        working.Text.ShouldBe(CzechText);
        working.Encoding.ShouldBe("utf-16");
        working.HasByteOrderMark.ShouldBeTrue();
        working.EncodingSource.ShouldBe(EncodingSource.ByteOrderMark);
        committed.Text.ShouldBe(CzechText);
    }

    [Fact]
    public async Task ReadAsync_WorkingTreeEncodingAttributeAppliesToTheWorkingTreeOnly()
    {
        _repository.WriteFile(".gitattributes", "*.txt working-tree-encoding=UTF-16LE\n");
        _repository.WriteFile("attributed.txt", Encoding.Unicode.GetBytes(CzechText));
        _repository.Commit("Attributed");

        var working = await ReadAsync(FileSide.WorkingTree, "attributed.txt");
        var committed = await ReadAsync(FileSide.Parse("HEAD"), "attributed.txt");

        working.Text.ShouldBe(CzechText);
        working.Encoding.ShouldBe("utf-16");
        working.EncodingSource.ShouldBe(EncodingSource.WorkingTreeEncodingAttribute);
        committed.Text.ShouldBe(CzechText);
        committed.EncodingSource.ShouldBe(EncodingSource.Utf8);
    }

    [Fact]
    public async Task ReadAsync_RequestedEncodingWins()
    {
        _repository.WriteFile("legacy.txt", Encoding.GetEncoding(1250).GetBytes(CzechText));
        _repository.Commit("Legacy");

        var content = await ReadAsync(FileSide.WorkingTree, "legacy.txt", encoding: "windows-1250");

        content.Text.ShouldBe(CzechText);
        content.EncodingSource.ShouldBe(EncodingSource.RequestedByUser);
    }

    [Fact]
    public async Task ReadAsync_UnknownRequestedEncodingIsRejected()
    {
        _repository.WriteFile("a.txt", "a\n");
        _repository.Commit("Initial");

        await Should.ThrowAsync<ArgumentException>(() => ReadAsync(FileSide.WorkingTree, "a.txt", encoding: "no-such-encoding"));
    }

    [Fact]
    public async Task ReadAsync_LfsPointerWithLocalObjectShowsTheRealContent()
    {
        var real = Encoding.UTF8.GetBytes("real content stored by LFS\n");
        var pointer = AddLfsFile("asset.txt", real, storeObject: true);

        var working = await ReadAsync(FileSide.WorkingTree, "asset.txt");
        var committed = await ReadAsync(FileSide.Parse("HEAD"), "asset.txt");

        working.Text.ShouldBe("real content stored by LFS\n");
        working.Lfs.ShouldBe(pointer);
        committed.Text.ShouldBe("real content stored by LFS\n");
        committed.Lfs.ShouldBe(pointer);
    }

    /// <summary>A path of the repository's own could name another computer, which reading would log in to.</summary>
    [Theory]
    [InlineData(true, ContentKind.Text)]
    [InlineData(false, ContentKind.LfsObjectMissing)]
    public async Task ReadAsync_TheLfsStoreOfTheRepositorysConfigIsUsedOnceItIsTrusted(bool trusted, ContentKind kind)
    {
        AddLfsFile("asset.txt", Encoding.UTF8.GetBytes("stored elsewhere\n"), storeObject: true, Path.Combine(_repository.GitDirectory, "other store"));
        _repository.Git("config", "lfs.storage", "other store");
        var store = Substitute.For<IRepositoryTrustStore>();
        store.IsTrustedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(trusted);
        _context = await Infrastructure.Repositories.CreateOpener(store).OpenAsync(_repository.Path, Token);

        (await ReadAsync(FileSide.WorkingTree, "asset.txt")).Kind.ShouldBe(kind);
    }

    [Fact]
    public async Task ReadAsync_LfsPointerWithoutLocalObjectIsReportedNotShown()
    {
        var pointer = AddLfsFile("missing.bin", new byte[] { 1, 2, 3, 4, 5 }, storeObject: false);

        var content = await ReadAsync(FileSide.Parse("HEAD"), "missing.bin");

        content.Kind.ShouldBe(ContentKind.LfsObjectMissing);
        content.Lfs.ShouldBe(pointer);
        content.Size.ShouldBe(5);
        content.Text.ShouldBeNull();
    }

    [Fact]
    public async Task ReadAsync_BinaryAndImages()
    {
        byte[] png = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0x0D];
        _repository.WriteFile("data.bin", new byte[] { 1, 0, 2, 3 }).WriteFile("logo.png", png).WriteFile("utf-32.txt", [0xFF, 0xFE, 0, 0, .. Encoding.UTF32.GetBytes("text\n")]);
        _repository.Commit("Binary");

        var binary = await ReadAsync(FileSide.Parse("HEAD"), "data.bin");
        var image = await ReadAsync(FileSide.WorkingTree, "logo.png");
        var utf32 = await ReadAsync(FileSide.WorkingTree, "utf-32.txt");

        binary.Kind.ShouldBe(ContentKind.Binary);
        binary.Size.ShouldBe(4);
        utf32.Kind.ShouldBe(ContentKind.Binary);
        image.Kind.ShouldBe(ContentKind.Image);
        image.MediaType.ShouldBe("image/png");
        Convert.FromBase64String(image.ImageBase64!).ShouldBe(png);
    }

    [Theory]
    [InlineData("89504E470D0A1A0A0000000D", "image/png")]
    [InlineData("FFD8FFE000104A464946", "image/jpeg")]
    [InlineData("474946383761", "image/gif")]
    [InlineData("474946383961", "image/gif")]
    [InlineData("424D3600000000000000", "image/bmp")]
    [InlineData("000001000100", "image/x-icon")]
    [InlineData("524946460000000057454250", "image/webp")]
    [InlineData("0000001C6674797061766966", "image/avif")]
    [InlineData("0000001C667479706D696631", "image/avif")]
    public async Task ReadAsync_ImagesAreKnownByTheirContent(string content, string mediaType)
    {
        _repository.WriteFile("picture.PNG", Convert.FromHexString(content)).WriteFile("picture.dat", Convert.FromHexString(content));

        var image = await ReadAsync(FileSide.WorkingTree, "picture.PNG");
        var other = await ReadAsync(FileSide.WorkingTree, "picture.dat");

        image.Kind.ShouldBe(ContentKind.Image);
        image.MediaType.ShouldBe(mediaType);
        other.Kind.ShouldNotBe(ContentKind.Image);
    }

    [Theory]
    [InlineData("../shared/logo.png", ContentKind.Text)]
    [InlineData("", ContentKind.Text)]
    [InlineData("RIFF\0\0\0\0WAVE", ContentKind.Binary)]
    public async Task ReadAsync_AFileThatIsOnlyNamedLikeAnImageIsNone(string content, ContentKind kind)
    {
        _repository.WriteFile("logo.png", content);
        _repository.Commit("Logo");

        (await ReadAsync(FileSide.WorkingTree, "logo.png")).Kind.ShouldBe(kind);
        (await ReadAsync(FileSide.Parse("HEAD"), "logo.png")).Kind.ShouldBe(kind);
    }

    [Fact]
    public async Task ReadAsync_LargeFilesNeedFull()
    {
        _repository.WriteFile("large.txt", new string('x', 2000));
        _repository.Commit("Large");
        var options = new ContentOptions { MaxInlineBytes = 1000 };

        var announced = await ReadAsync(FileSide.Parse("HEAD"), "large.txt", options);
        var announcedWorking = await ReadAsync(FileSide.WorkingTree, "large.txt", options);
        var loaded = await ReadAsync(FileSide.Parse("HEAD"), "large.txt", options, full: true);

        announced.Kind.ShouldBe(ContentKind.TooLarge);
        announced.Size.ShouldBe(2000);
        announcedWorking.Kind.ShouldBe(ContentKind.TooLarge);
        loaded.Text!.Length.ShouldBe(2000);
    }

    [Fact]
    public async Task ReadAsync_MissingSides()
    {
        _repository.WriteFile("a.txt", "a\n");
        _repository.Commit("Initial");
        _repository.WriteFile("new.txt", "new\n");

        (await ReadAsync(FileSide.Parse("HEAD"), "new.txt")).Kind.ShouldBe(ContentKind.Missing);
        (await ReadAsync(FileSide.Index, "new.txt")).Kind.ShouldBe(ContentKind.Missing);
        (await ReadAsync(FileSide.WorkingTree, "gone.txt")).Kind.ShouldBe(ContentKind.Missing);
        (await ReadAsync(FileSide.Parse("HEAD"), "new.txt")).Size.ShouldBe(0);
    }

    [Fact]
    public async Task ReadAsync_BothVersionsOfAConflictedFile()
    {
        _repository.WriteFile("both.txt", "ancestor\n").WriteFile("deleted.txt", "ancestor\n");
        _repository.Commit("Initial");
        _repository.Git("switch", "--quiet", "--create", "topic");
        _repository.WriteFile("both.txt", "topic ž\n").WriteFile("deleted.txt", "topic\n");
        _repository.Commit("Topic");
        _repository.Git("switch", "--quiet", "main");
        _repository.WriteFile("both.txt", "main ž\n").DeleteFile("deleted.txt");
        _repository.Commit("Main");
        _repository.TryGit("merge", "--quiet", "topic").ExitCode.ShouldNotBe(0);

        (await ReadAsync(FileSide.Parse("conflict:head"), "both.txt")).Text.ShouldBe("main ž\n");
        (await ReadAsync(FileSide.Parse("conflict:incoming"), "both.txt")).Text.ShouldBe("topic ž\n");
        (await ReadAsync(FileSide.Parse("conflict:base"), "deleted.txt")).Text.ShouldBe("ancestor\n");
        (await ReadAsync(FileSide.ConflictHead, "deleted.txt")).Kind.ShouldBe(ContentKind.Missing);
        (await ReadAsync(FileSide.ConflictIncoming, "deleted.txt")).Text.ShouldBe("topic\n");

        _repository.Git("add", "both.txt");
        (await ReadAsync(FileSide.ConflictHead, "both.txt")).Kind.ShouldBe(ContentKind.Missing);
    }

    [Fact]
    public async Task ReadAsync_WorkingTreeSymlinkShowsItsTarget()
    {
        _repository.WriteFile("target.txt", "content\n");
        _repository.Commit("Initial");
        File.CreateSymbolicLink(_repository.FullPath("link"), "target.txt");

        (await ReadAsync(FileSide.WorkingTree, "link")).Text.ShouldBe("target.txt");
    }

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData(".git/config")]
    public async Task ReadAsync_RejectsPathsOutsideTheRepository(string path)
    {
        _repository.WriteFile("a.txt", "a\n");
        _repository.Commit("Initial");

        await Should.ThrowAsync<InvalidRepositoryPathException>(() => ReadAsync(FileSide.WorkingTree, path));
        await Should.ThrowAsync<InvalidRepositoryPathException>(() => ReadAsync(FileSide.Parse("HEAD"), path));
    }

    [Theory]
    [InlineData("--output=x")]
    [InlineData("HEAD:other")]
    [InlineData("conflict:other")]
    [InlineData("HEAD other")]
    public void FileSide_RejectsRevisionsThatChangeTheCommand(string revision) =>
        Should.Throw<ArgumentException>(() => FileSide.Parse(revision));

    private async Task<FileContent> ReadAsync(FileSide side, string path, ContentOptions? options = null, bool full = false, string? encoding = null)
    {
        _context ??= await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var reader = new FileContentReader(Options.Create(options ?? new ContentOptions()), Options.Create(new GitOptions()));
        return await reader.ReadAsync(_context, side, path, full, encoding, Token);
    }

    private LfsPointer AddLfsFile(string path, byte[] content, bool storeObject, string? lfsDirectory = null)
    {
        var oid = Convert.ToHexStringLower(SHA256.HashData(content));
        var pointer = new LfsPointer(oid, content.Length);
        _repository.WriteFile(path, $"version https://git-lfs.github.com/spec/v1\noid sha256:{oid}\nsize {content.Length}\n");
        _repository.Commit("LFS pointer");
        if (storeObject)
        {
            var objectPath = Path.Combine(lfsDirectory ?? Path.Combine(_repository.GitDirectory, "lfs"), "objects", oid[..2], oid[2..4], oid);
            Directory.CreateDirectory(Path.GetDirectoryName(objectPath)!);
            File.WriteAllBytes(objectPath, content);
        }

        return pointer;
    }
}
