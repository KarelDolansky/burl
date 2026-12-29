using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Burl.Core.Content;
using Burl.Core.Git;
using Burl.Core.Repositories;
using Burl.Core.Storage;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Writing;
using Burl.Testing;
using Microsoft.Extensions.Options;

namespace Burl.Core.Tests.Content;

public sealed class WorkingTreeFileWriterTests : IAsyncLifetime
{
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly FileContentReader _reader = new(Options.Create(new ContentOptions()), Options.Create(new GitOptions()));
    private readonly SessionTempDirectory _temp = new();
    private readonly RepositoryWriter _writer = Writers.Create();
    private RepositoryContext _context = null!;

    static WorkingTreeFileWriterTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public async ValueTask InitializeAsync()
    {
        _repository.WriteFile("README.md", "readme\n");
        _repository.Commit("Initial");
        _context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
    }

    public async ValueTask DisposeAsync()
    {
        await _context.DisposeAsync();
        _temp.Dispose();
        _repository.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public static TheoryData<string, byte[], string, byte[]> Encodings => new()
    {
        { "utf-8", Bytes("one\ntwo\n"), "one\n2\n", Bytes("one\n2\n") },
        { "utf-8 BOM", [0xEF, 0xBB, 0xBF, .. Bytes("one\ntwo\n")], "one\nž\n", [0xEF, 0xBB, 0xBF, .. Bytes("one\nž\n")] },
        { "windows-1250", [0x9E, 0x6C, 0x75, 0x9D, 0x6F, 0x75, 0xE8, 0x6B, 0xFD, 0x0A], "kůň\n", [0x6B, 0xF9, 0xF2, 0x0A] },
        { "utf-16 BOM", [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("a\r\nb\r\n")], "a\nž\n", [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("a\r\nž\r\n")] },
        { "crlf", Bytes("one\r\ntwo\r\nthree\r\n"), "1\n2\r\n3\n4", Bytes("1\r\n2\r\n3\r\n4") },
        { "lf", Bytes("one\ntwo\nthree\n"), "a\r\nb\n", Bytes("a\nb\n") },
        { "mixed, unchanged", Bytes("a\r\nb\nc\rd\n"), "a\nb\nc\nd\n", Bytes("a\r\nb\nc\rd\n") },
        { "mixed, a changed line", Bytes("a\r\nb\r\nc\nd\r\n"), "a\r\nb\r\nC\r\nd\r\n", Bytes("a\r\nb\r\nC\nd\r\n") },
        { "mixed, added lines", Bytes("a\nb\r\nc\r\n"), "0\na\nb\nB\n1\nc\n", Bytes("0\r\na\nb\r\nB\r\n1\r\nc\r\n") },
        { "mixed, removed lines", Bytes("a\nb\r\nc\r\nd\ne\r\n"), "b\nd\ne\n", Bytes("b\r\nd\ne\r\n") },
        { "mixed, an empty line after a lone cr", Bytes("a\r\nb\rc\n"), "a\nb\n\n", Bytes("a\r\nb\r\r\n") },
        { "mixed, without a last line break", Bytes("a\nb\r\nc\r\nd"), "a\nb\nc\nd\ne\n", Bytes("a\nb\r\nc\r\nd\r\ne\r\n") },
    };

    [Theory]
    [MemberData(nameof(Encodings))]
    public async Task SavesExactlyTheExpectedBytes(string name, byte[] original, string edited, byte[] expected)
    {
        var path = $"files/{name}.txt";
        var encoding = name == "windows-1250" ? "windows-1250" : null;
        _repository.WriteFile(path, original);
        var read = await _reader.ReadAsync(_context, FileSide.WorkingTree, path, full: false, encoding, Token);

        var result = await WorkingTreeFileWriter.SaveAsync(
            _writer, _temp, _context,
            path,
            new FileSaveRequest(edited, read.Encoding!, read.HasByteOrderMark, read.ContentHash!),
            Token);

        var written = await File.ReadAllBytesAsync(_repository.FullPath(path), Token);
        written.ShouldBe(expected);
        result.ShouldBe(new FileSaveResult(ContentHash.Of(written), written.Length));
        Directory.EnumerateFiles(_repository.FullPath("files")).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task SavesAFileWithTheLongestPossibleName()
    {
        var path = new string('a', 251) + ".txt";
        _repository.WriteFile(path, "one\n");
        var read = await _reader.ReadAsync(_context, FileSide.WorkingTree, path, full: false, encoding: null, Token);

        await WorkingTreeFileWriter.SaveAsync(_writer, _temp, _context, path, new FileSaveRequest("two\n", read.Encoding!, read.HasByteOrderMark, read.ContentHash!), Token);

        (await File.ReadAllTextAsync(_repository.FullPath(path), Token)).ShouldBe("two\n");
    }

    public static TheoryData<string?, byte[]> LossyContents => new()
    {
        { null, [0xEF, 0xBB, 0xBF, .. Bytes("one\ntwo "), 0xE8, 0xF8, 0x0A] },
        { "utf-8", [.. Bytes("one\ntwo "), 0xE8, 0xF8, 0x0A] },
        { null, [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("one\n"), 0x61] },
    };

    [Theory]
    [MemberData(nameof(LossyContents))]
    public async Task RefusesToReplaceBytesThatAreNotValidInTheEncoding(string? encoding, byte[] original)
    {
        _repository.WriteFile("mixed.txt", original);
        var read = await _reader.ReadAsync(_context, FileSide.WorkingTree, "mixed.txt", full: false, encoding, Token);

        read.IsLossy.ShouldBeTrue();
        await Should.ThrowAsync<LossyEncodingException>(() => WorkingTreeFileWriter.SaveAsync(
            _writer, _temp, _context,
            "mixed.txt",
            new FileSaveRequest("1\n" + read.Text, read.Encoding!, read.HasByteOrderMark, read.ContentHash!),
            Token));
        (await File.ReadAllBytesAsync(_repository.FullPath("mixed.txt"), Token)).ShouldBe(original);

        var other = await _reader.ReadAsync(_context, FileSide.WorkingTree, "mixed.txt", full: false, "iso-8859-1", Token);
        other.IsLossy.ShouldBeFalse();
    }

    [Fact]
    public async Task KeepsTheExecutableBit()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        _repository.WriteFile("run.sh", "#!/bin/sh\necho one\n");
        var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute;
        File.SetUnixFileMode(_repository.FullPath("run.sh"), mode);

        await SaveAsync("run.sh", "#!/bin/sh\necho two\n");

        File.GetUnixFileMode(_repository.FullPath("run.sh")).ShouldBe(mode);
        (await File.ReadAllTextAsync(_repository.FullPath("run.sh"), Token)).ShouldBe("#!/bin/sh\necho two\n");
    }

    [Fact]
    public async Task RefusesWhenTheFileChangedOnDisk()
    {
        _repository.WriteFile("a.txt", "mine\n");
        var read = await _reader.ReadAsync(_context, FileSide.WorkingTree, "a.txt", full: false, null, Token);
        _repository.WriteFile("a.txt", "theirs\n");

        var error = await Should.ThrowAsync<FileChangedOnDiskException>(() =>
            WorkingTreeFileWriter.SaveAsync(_writer, _temp, _context, "a.txt", new FileSaveRequest("edited\n", "utf-8", false, read.ContentHash!), Token));

        error.CurrentHash.ShouldBe(ContentHash.Of(Bytes("theirs\n")));
        (await File.ReadAllTextAsync(_repository.FullPath("a.txt"), Token)).ShouldBe("theirs\n");
    }

    [Fact]
    public async Task RefusesWhenTheFileWasDeleted()
    {
        _repository.WriteFile("a.txt", "mine\n");
        var read = await _reader.ReadAsync(_context, FileSide.WorkingTree, "a.txt", full: false, null, Token);
        _repository.DeleteFile("a.txt");

        var error = await Should.ThrowAsync<FileChangedOnDiskException>(() =>
            WorkingTreeFileWriter.SaveAsync(_writer, _temp, _context, "a.txt", new FileSaveRequest("edited\n", "utf-8", false, read.ContentHash!), Token));

        error.CurrentHash.ShouldBeNull();
        File.Exists(_repository.FullPath("a.txt")).ShouldBeFalse();
    }

    [Fact]
    public async Task RefusesCharactersTheEncodingCannotRepresent()
    {
        _repository.WriteFile("cz.txt", [0x9E, 0x0A]);
        var read = await _reader.ReadAsync(_context, FileSide.WorkingTree, "cz.txt", full: false, "windows-1250", Token);

        var error = await Should.ThrowAsync<UnrepresentableCharactersException>(() =>
            WorkingTreeFileWriter.SaveAsync(_writer, _temp, _context, "cz.txt", new FileSaveRequest("ž € 日本 😀 日\n", "windows-1250", false, read.ContentHash!), Token));

        error.Encoding.ShouldBe("windows-1250");
        error.Characters.ShouldBe(["日", "本", "😀"]);
        error.Message.ShouldContain("'😀' (U+1F600)");
        (await File.ReadAllBytesAsync(_repository.FullPath("cz.txt"), Token)).ShouldBe([0x9E, 0x0A]);
    }

    [Fact]
    public async Task RefusesAByteOrderMarkForAnEncodingWithoutOne()
    {
        _repository.WriteFile("a.txt", "a\n");

        await Should.ThrowAsync<ArgumentException>(() =>
            WorkingTreeFileWriter.SaveAsync(_writer, _temp, _context, "a.txt", new FileSaveRequest("b\n", "windows-1250", true, ContentHash.Of(Bytes("a\n"))), Token));
    }

    [Fact]
    public async Task RefusesAReadOnlyFile()
    {
        _repository.WriteFile("locked.txt", "a\n");
        File.SetAttributes(_repository.FullPath("locked.txt"), FileAttributes.ReadOnly);

        await Should.ThrowAsync<ReadOnlyFileException>(() => SaveAsync("locked.txt", "b\n"));

        File.SetAttributes(_repository.FullPath("locked.txt"), FileAttributes.Normal);
        (await File.ReadAllTextAsync(_repository.FullPath("locked.txt"), Token)).ShouldBe("a\n");
    }

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData(".git/config")]
    [InlineData("files/../../outside.txt")]
    [InlineData("/etc/passwd")]
    public async Task RefusesPathsOutsideTheWorkingTree(string path)
    {
        var config = await File.ReadAllBytesAsync(Path.Combine(_repository.GitDirectory, "config"), Token);

        await Should.ThrowAsync<InvalidRepositoryPathException>(() =>
            WorkingTreeFileWriter.SaveAsync(_writer, _temp, _context, path, new FileSaveRequest("x", "utf-8", false, ContentHash.Of(config)), Token));

        (await File.ReadAllBytesAsync(Path.Combine(_repository.GitDirectory, "config"), Token)).ShouldBe(config);
    }

    [Fact]
    public async Task RefusesADirectoryLinkThatLeadsOutside()
    {
        var outside = Directory.CreateTempSubdirectory("burl-outside-");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(outside.FullName, "secret.txt"), "secret\n", Token);
            Directory.CreateSymbolicLink(_repository.FullPath("escape"), outside.FullName);

            await Should.ThrowAsync<InvalidRepositoryPathException>(() => SaveAsync("escape/secret.txt", "changed\n", "secret\n"));

            (await File.ReadAllTextAsync(Path.Combine(outside.FullName, "secret.txt"), Token)).ShouldBe("secret\n");
        }
        finally
        {
            outside.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task WaitsForAnotherProgramThatHasTheFileOpen()
    {
        _repository.WriteFile("files/held.txt", "one\n");
        Task saving;
        await using (new FileStream(_repository.FullPath("files/held.txt"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            saving = SaveAsync("files/held.txt", "two\n", "one\n");
            await Task.Delay(100, Token);
        }

        await saving;

        File.ReadAllText(_repository.FullPath("files/held.txt")).ShouldBe("two\n");
        Directory.EnumerateFiles(_repository.FullPath("files")).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task LeavesTheFileAndNothingElseWhenItCannotBeReplaced()
    {
        _repository.WriteFile("files/held.txt", "one\n");
        using (HeldFile.Hold(_repository.FullPath("files/held.txt")))
        {
            var failure = await Record.ExceptionAsync(() => SaveAsync("files/held.txt", "two\n", "one\n"));

            (failure is IOException or UnauthorizedAccessException).ShouldBeTrue(failure?.ToString());
        }

        File.ReadAllText(_repository.FullPath("files/held.txt")).ShouldBe("one\n");
        Directory.EnumerateFiles(_repository.FullPath("files")).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task TheFileIsThereAtAnyMoment()
    {
        _repository.WriteFile("files/watched.txt", "0\n");
        var directory = _repository.FullPath("files");
        long looks = 0;
        long missing = 0;

        // It reads the directory: Windows would refuse the plain rename while the file itself is open.
        await WhileAsync(
            () =>
            {
                missing += Directory.EnumerateFiles(directory, "watched.txt").Any() ? 0 : 1;
                looks++;
            },
            () => SaveManyTimesAsync("files/watched.txt"));

        looks.ShouldBePositive();
        missing.ShouldBe(0, $"of {looks}");
        Directory.EnumerateFiles(directory).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task SavesWhileAScannerOpensEveryNewFile()
    {
        _repository.WriteFile("files/scanned.txt", "0\n");
        var directory = _repository.FullPath("files");
        var seen = new HashSet<string>(StringComparer.Ordinal);

        await WhileAsync(
            () =>
            {
                foreach (var file in Directory.EnumerateFiles(directory, "*.burl-save").Where(seen.Add))
                {
                    try
                    {
                        using var open = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        Thread.Sleep(5);
                    }
                    catch (IOException)
                    {
                        // Burl still writes it, or it has replaced the target.
                    }
                }
            },
            () => SaveManyTimesAsync("files/scanned.txt"));

        Directory.EnumerateFiles(directory).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task SwapInAsync_NeverDeletesTheOnlyCopy()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Elsewhere a rename never deletes the target first.");
        _repository.WriteFile("files/lost.txt", "one\n");
        _repository.WriteFile("files/temporary", "two\n");
        var swaps = 0;

        await WorkingTreeFileWriter.SwapInAsync(
            _repository.FullPath("files/temporary"),
            _repository.FullPath("files/lost.txt"),
            () => File.Exists(_repository.FullPath("files/lost.txt")).ShouldBeTrue(),
            (_, location, _) =>
            {
                swaps++;
                File.Delete(location);
                throw new IOException("The disk stopped after the target was deleted.");
            },
            Token);

        swaps.ShouldBe(1);
        (await File.ReadAllTextAsync(_repository.FullPath("files/lost.txt"), Token)).ShouldBe("two\n");
        Directory.EnumerateFiles(_repository.FullPath("files")).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task SwapInAsync_DoesNotBringBackAFileThatAnotherProgramDeletesBetweenTheAttempts()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Elsewhere there is one attempt.");
        _repository.WriteFile("files/deleted.txt", "one\n");
        _repository.WriteFile("files/temporary", "two\n");
        var swaps = 0;
        var deletion = Task.CompletedTask;

        await Should.ThrowAsync<FileChangedOnDiskException>(() => WorkingTreeFileWriter.SwapInAsync(
            _repository.FullPath("files/temporary"),
            _repository.FullPath("files/deleted.txt"),
            () =>
            {
                if (!File.Exists(_repository.FullPath("files/deleted.txt")))
                {
                    throw new FileChangedOnDiskException("The file was deleted.");
                }
            },
            (_, location, _) =>
            {
                if (++swaps == 3)
                {
                    deletion = DeleteSoonAsync(location);
                }

                throw new IOException("Another program has the file open.");
            },
            Token));

        await deletion;
        Directory.EnumerateFiles(_repository.FullPath("files")).ShouldBeEmpty();

        static async Task DeleteSoonAsync(string location)
        {
            await Task.Delay(75, Token);
            File.Delete(location);
        }
    }

    [Fact]
    public async Task ReplacesAFileThatAnotherProgramKeepsOpen()
    {
        _repository.WriteFile("files/open.txt", "one\n");
        using var open = new StreamReader(new FileStream(
            _repository.FullPath("files/open.txt"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));

        await SaveAsync("files/open.txt", "two\n", "one\n");

        (await File.ReadAllTextAsync(_repository.FullPath("files/open.txt"), Token)).ShouldBe("two\n");
        (await open.ReadToEndAsync(Token)).ShouldBe("one\n");
        Directory.EnumerateFiles(_repository.FullPath("files")).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task KeepsTheLettersOfTheNameOnDisk()
    {
        _repository.WriteFile("files/Read Me.txt", "one\n");
        Assert.SkipUnless(File.Exists(_repository.FullPath("files/read me.txt")), "The file system tells upper from lower case.");

        await SaveAsync("files/read me.txt", "two\n", "one\n");

        Directory.EnumerateFiles(_repository.FullPath("files")).Select(file => Path.GetFileName(file)).ShouldBe(["Read Me.txt"]);
        (await File.ReadAllTextAsync(_repository.FullPath("files/Read Me.txt"), Token)).ShouldBe("two\n");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task KeepsWhatWindowsStoresBesideTheContent(bool inheritsRights)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Only Windows stores it.");
            return;
        }

        _repository.WriteFile("private.txt", "one\n");
        var file = new FileInfo(_repository.FullPath("private.txt"));
        await File.WriteAllTextAsync(file.FullName + ":note", "beside", Token);
        var created = new DateTime(2020, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        file.CreationTimeUtc = created;
        file.Attributes |= FileAttributes.Hidden;
        var rights = file.GetAccessControl();
        rights.SetAccessRuleProtection(isProtected: !inheritsRights, preserveInheritance: false);
        rights.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.FullControl, AccessControlType.Allow));
        file.SetAccessControl(rights);
        var before = RightsOf(file);

        await SaveAsync("private.txt", "two\n", "one\n");

        file.Refresh();
        (await File.ReadAllTextAsync(file.FullName, Token)).ShouldBe("two\n");
        (await File.ReadAllTextAsync(file.FullName + ":note", Token)).ShouldBe("beside");
        file.CreationTimeUtc.ShouldBe(created);
        file.Attributes.HasFlag(FileAttributes.Hidden).ShouldBeTrue();
        RightsOf(file).ShouldBe(before);
    }

    [Fact]
    public async Task KeepsAnEncryptedFileEncrypted()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Only Windows encrypts single files.");
            return;
        }

        _repository.WriteFile("secret.txt", "one\n");
        var location = _repository.FullPath("secret.txt");
        try
        {
            File.Encrypt(location);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or PlatformNotSupportedException)
        {
            Assert.Skip($"Windows does not encrypt files here: {ex.Message}");
        }

        await SaveAsync("secret.txt", "two\n", "one\n");

        File.GetAttributes(location).HasFlag(FileAttributes.Encrypted).ShouldBeTrue();
        (await File.ReadAllTextAsync(location, Token)).ShouldBe("two\n");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RefusesAFileTheUserMayNotWriteOrDelete(bool deniesWriting)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Only Windows has these rights for a file.");
            return;
        }

        var denied = deniesWriting ? FileSystemRights.WriteData : FileSystemRights.Delete;
        _repository.WriteFile("files/denied.txt", "one\n");
        var user = WindowsIdentity.GetCurrent().User!;
        var directory = new DirectoryInfo(_repository.FullPath("files"));
        var ofDirectory = directory.GetAccessControl();
        ofDirectory.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.DeleteSubdirectoriesAndFiles, AccessControlType.Deny));
        directory.SetAccessControl(ofDirectory);
        var file = new FileInfo(_repository.FullPath("files/denied.txt"));
        var rights = file.GetAccessControl();
        rights.AddAccessRule(new FileSystemAccessRule(user, denied, AccessControlType.Deny));
        file.SetAccessControl(rights);

        await Should.ThrowAsync<ReadOnlyFileException>(() => SaveAsync("files/denied.txt", "two\n", "one\n"));

        (await File.ReadAllTextAsync(file.FullName, Token)).ShouldBe("one\n");
        directory.EnumerateFiles().ShouldHaveSingleItem();
        rights.RemoveAccessRule(new FileSystemAccessRule(user, denied, AccessControlType.Deny));
        file.SetAccessControl(rights);
        ofDirectory.RemoveAccessRule(new FileSystemAccessRule(user, FileSystemRights.DeleteSubdirectoriesAndFiles, AccessControlType.Deny));
        directory.SetAccessControl(ofDirectory);
    }

    [Fact]
    public async Task NeverShowsAPrivateFileToOthersWhileItSaves()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var secret = new string('s', 16 * 1024 * 1024);
        _repository.WriteFile("private/secrets.env", secret);
        File.SetUnixFileMode(_repository.FullPath("private/secrets.env"), Private);
        var seen = new HashSet<UnixFileMode>();

        var saving = Task.Run(() => SaveAsync("private/secrets.env", "changed" + secret, secret), Token);
        while (!saving.IsCompleted)
        {
            foreach (var file in Directory.EnumerateFiles(_repository.FullPath("private")))
            {
                try
                {
                    seen.Add(File.GetUnixFileMode(file));
                }
                catch (FileNotFoundException)
                {
                    // The temporary file has just replaced the target.
                }
            }
        }

        await saving;
        seen.ShouldBe([Private]);
    }

    [Fact]
    public async Task RefusesDirectoryLinksThatLeadToTheConfigOfTheRepository()
    {
        var config = Path.Combine(_repository.GitDirectory, "config");
        var original = await File.ReadAllTextAsync(config, Token);
        Directory.CreateSymbolicLink(_repository.FullPath("docs"), ".git");

        await Should.ThrowAsync<InvalidRepositoryPathException>(() => SaveAsync("docs/config", "changed\n", original));
        await Should.ThrowAsync<InvalidRepositoryPathException>(() =>
            _reader.ReadAsync(_context, FileSide.WorkingTree, "docs/config", full: false, null, Token));

        (await File.ReadAllTextAsync(config, Token)).ShouldBe(original);
    }

    [Fact]
    public async Task RefusesASymbolicLinkAndADirectory()
    {
        _repository.WriteFile("target.txt", "target\n");
        File.CreateSymbolicLink(_repository.FullPath("link.txt"), "target.txt");
        Directory.CreateDirectory(_repository.FullPath("folder"));

        await Should.ThrowAsync<InvalidRepositoryPathException>(() => SaveAsync("link.txt", "changed\n", "target\n"));
        await Should.ThrowAsync<InvalidRepositoryPathException>(() => SaveAsync("folder", "changed\n", ""));

        (await File.ReadAllTextAsync(_repository.FullPath("target.txt"), Token)).ShouldBe("target\n");
    }

    [Fact]
    public async Task RefusesAFifoWithoutOpeningIt()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var fifo = _repository.FullPath("pipe");
        using (var mkfifo = System.Diagnostics.Process.Start("mkfifo", [fifo]))
        {
            await mkfifo.WaitForExitAsync(Token);
            mkfifo.ExitCode.ShouldBe(0);
        }

        await Should.ThrowAsync<InvalidRepositoryPathException>(() => SaveAsync("pipe", "changed\n", ""));
        await Should.ThrowAsync<InvalidRepositoryPathException>(() =>
            _reader.ReadAsync(_context, FileSide.WorkingTree, "pipe", full: false, null, Token));
    }

    [Fact]
    public async Task RefusesABareRepository()
    {
        var bare = Directory.CreateTempSubdirectory("burl-bare-");
        try
        {
            GitCli.Expect(bare.FullName, null, "init", "--quiet", "--bare");
            await using var context = await Infrastructure.Repositories.OpenAsync(bare.FullName);

            await Should.ThrowAsync<ArgumentException>(() =>
                WorkingTreeFileWriter.SaveAsync(_writer, _temp, context, "a.txt", new FileSaveRequest("x", "utf-8", false, ""), Token));
        }
        finally
        {
            TestDirectory.Delete(bare.FullName);
        }
    }

    private async Task SaveAsync(string path, string content, string? original = null)
    {
        var hash = ContentHash.Of(original is null ? await File.ReadAllBytesAsync(_repository.FullPath(path), Token) : Bytes(original));
        await WorkingTreeFileWriter.SaveAsync(_writer, _temp, _context, path, new FileSaveRequest(content, "utf-8", false, hash), Token);
    }

    private async Task SaveManyTimesAsync(string path)
    {
        for (var i = 0; i < 100; i++)
        {
            await SaveAsync(path, $"{(i + 1) % 10}\n", $"{i % 10}\n");
        }
    }

    /// <summary>Repeats a step on another thread until the work ends.</summary>
    private static async Task WhileAsync(Action step, Func<Task> work)
    {
        using var done = new CancellationTokenSource();
        var repeating = Task.Run(
            () =>
            {
                while (!done.IsCancellationRequested)
                {
                    step();
                }
            },
            Token);
        try
        {
            await work();
        }
        finally
        {
            await done.CancelAsync();
            await repeating;
        }
    }

    [SupportedOSPlatform("windows")]
    private static string RightsOf(FileInfo file) =>
        file.GetAccessControl(AccessControlSections.Access).GetSecurityDescriptorSddlForm(AccessControlSections.Access);

    private static byte[] Bytes(string text) => new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text);
}
