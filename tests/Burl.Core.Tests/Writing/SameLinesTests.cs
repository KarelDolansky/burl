using System.Text;
using Burl.Core.Writing;

namespace Burl.Core.Tests.Writing;

public sealed class SameLinesTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("", "", true)]
    [InlineData("one\ntwo\n", "one\r\ntwo\r\n", true)]
    [InlineData("one\r\ntwo\n", "one\ntwo\r\n", true)]
    [InlineData("one\n", "one", false)]
    [InlineData("one\r", "one", false)]
    [InlineData("one\r\r\n", "one\r\n", false)]
    [InlineData("one\r\n\r", "one\n\r", true)]
    [InlineData("one\rtwo", "one\ntwo", false)]
    [InlineData("one\rtwo", "onetwo", false)]
    [InlineData("one\ntwo\n", "one\ntwx\n", false)]
    [InlineData("", "\r", false)]
    [InlineData("\r\n", "\n", true)]
    public async Task AreInAsync_LeavesOutOnlyCarriageReturnsBeforeLineFeeds(string one, string other, bool areSame)
    {
        foreach (var step in new[] { 1, 2, 3, 1000 })
        {
            (await AreSameAsync(one, other, step)).ShouldBe(areSame);
            (await AreSameAsync(other, one, step)).ShouldBe(areSame);
        }
    }

    /// <summary>The ends of the blocks are at other places in both contents, also between a carriage return and its line feed.</summary>
    [Theory]
    [InlineData(81_917)]
    [InlineData(81_918)]
    [InlineData(81_919)]
    [InlineData(81_920)]
    [InlineData(163_839)]
    public async Task AreInAsync_ComparesContentsOfSeveralBlocks(int length)
    {
        var line = new string('a', length);
        var text = string.Concat(Enumerable.Repeat(line + "\n", 5)) + "end\n";

        (await AreSameAsync(text, text.Replace("\n", "\r\n", StringComparison.Ordinal), int.MaxValue)).ShouldBeTrue();
        (await AreSameAsync(text, text.Replace("end", "enD", StringComparison.Ordinal), int.MaxValue)).ShouldBeFalse();
        (await AreSameAsync(text, text.Replace("a\na", "a\ra", StringComparison.Ordinal), int.MaxValue)).ShouldBeFalse();
        (await AreSameAsync(text, text[..^1], int.MaxValue)).ShouldBeFalse();
    }

    private static async Task<bool> AreSameAsync(string one, string other, int step) =>
        await SameLines.AreInAsync(new SteppingStream(one, step), new SteppingStream(other, 1000), Token);

    /// <summary>Gives at most a number of bytes at once, as a pipe can.</summary>
    private sealed class SteppingStream(string content, int step) : MemoryStream(Encoding.ASCII.GetBytes(content))
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer[..Math.Min(buffer.Length, step)], cancellationToken);
    }
}
