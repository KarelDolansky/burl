using Burl.Core.Storage;

namespace Burl.Core.Tests.Storage;

public sealed class WindowsFileTests
{
    [Theory]
    [InlineData(@"C:\work\", @"\\?\C:\work\")]
    [InlineData(@"\\server\share\", @"\\?\UNC\server\share\")]
    [InlineData(@"\\?\C:\work\", @"\\?\C:\work\")]
    public void LongPath_GetsTheFormThatWindowsTakes(string directory, string expected)
    {
        var file = new string('x', 260);

        WindowsFile.Extended(directory + file).ShouldBe(expected + file);
        WindowsFile.Extended(directory + "x").ShouldBe(directory + "x");
    }

    /// <summary>The mark would keep Burl from deleting its own temporary file.</summary>
    [Fact]
    public void CopyProperties_LeavesOutTheMarkOfAReadOnlyFile()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Only Windows has these attributes.");
            return;
        }

        var directory = Directory.CreateTempSubdirectory("burl-properties-");
        var original = Path.Combine(directory.FullName, "original.txt");
        File.WriteAllText(original, "one");
        File.SetAttributes(original, FileAttributes.ReadOnly | FileAttributes.Hidden);
        try
        {
            using var copy = new FileStream(Path.Combine(directory.FullName, "copy.txt"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
            WindowsFile.CopyProperties(original, copy);

            var attributes = File.GetAttributes(copy.SafeFileHandle);
            attributes.HasFlag(FileAttributes.Hidden).ShouldBeTrue();
            attributes.HasFlag(FileAttributes.ReadOnly).ShouldBeFalse();
        }
        finally
        {
            File.SetAttributes(original, FileAttributes.Normal);
            directory.Delete(recursive: true);
        }
    }
}
