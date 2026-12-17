using Burl.Host.Integration;

namespace Burl.Host.Tests.Integration;

public sealed class PathListTests
{
    [Theory]
    [InlineData(null, @"C:\Burl\current")]
    [InlineData("", @"C:\Burl\current")]
    [InlineData(@"%USERPROFILE%\bin", @"%USERPROFILE%\bin;C:\Burl\current")]
    [InlineData(@"C:\Tools;", @"C:\Tools;C:\Burl\current")]
    [InlineData(@"C:\Tools;c:\burl\CURRENT\;D:\x", @"C:\Tools;c:\burl\CURRENT\;D:\x")]
    [InlineData(@"""C:\Burl\current""", @"""C:\Burl\current""")]
    public void Add_appends_a_directory_once(string? list, string expected)
    {
        PathList.Add(list, @"C:\Burl\current").ShouldBe(expected);
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData(@"C:\Burl\current", "")]
    [InlineData(@"%USERPROFILE%\bin;C:\Burl\current\;;D:\x", @"%USERPROFILE%\bin;;D:\x")]
    [InlineData(@"C:\Tools;C:\Burl\currentish", @"C:\Tools;C:\Burl\currentish")]
    public void Remove_keeps_every_other_entry_as_it_was(string? list, string expected)
    {
        PathList.Remove(list, @"C:\Burl\current").ShouldBe(expected);
    }
}
