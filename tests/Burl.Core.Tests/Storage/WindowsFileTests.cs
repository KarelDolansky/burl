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
}
