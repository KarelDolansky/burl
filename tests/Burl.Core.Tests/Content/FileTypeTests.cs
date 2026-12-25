using Burl.Core.Content;

namespace Burl.Core.Tests.Content;

public sealed class FileTypeTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("burl-file-type-");

    public void Dispose() => _directory.Delete(recursive: true);

    private string At(string name) => Path.Combine(_directory.FullName, name);

    [Fact]
    public void TellsFilesDirectoriesLinksAndMissingPathsApart()
    {
        File.WriteAllText(At("file.txt"), "x");
        Directory.CreateDirectory(At("folder"));
        File.CreateSymbolicLink(At("link"), "file.txt");
        File.CreateSymbolicLink(At("dangling"), "nowhere");
        Directory.CreateSymbolicLink(At("folder-link"), At("folder"));

        FileType.Of(At("file.txt")).ShouldBe(FileKind.Regular);
        FileType.Of(At("folder")).ShouldBe(FileKind.Directory);
        FileType.Of(At("link")).ShouldBe(FileKind.SymbolicLink);
        FileType.Of(At("dangling")).ShouldBe(FileKind.SymbolicLink);
        FileType.Of(At("folder-link")).ShouldBe(FileKind.SymbolicLink);
        FileType.Of(At("missing")).ShouldBe(FileKind.Missing);
        FileType.Of(Path.Combine(At("file.txt"), "below")).ShouldBe(FileKind.Missing);
        FileType.Of(At(new string('x', 300))).ShouldBe(FileKind.Missing);
    }

    [Fact]
    public async Task ReportsAFifoAsOther()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        using (var mkfifo = System.Diagnostics.Process.Start("mkfifo", [At("pipe")]))
        {
            await mkfifo.WaitForExitAsync(TestContext.Current.CancellationToken);
        }

        FileType.Of(At("pipe")).ShouldBe(FileKind.Other);
        FileType.Of("/dev/null").ShouldBe(FileKind.Other);
    }
}
