using System.Globalization;
using System.Text;

namespace Burl.Benchmarks.Generation;

/// <summary>Writes the <c>git fast-import</c> stream format: commits with inline file contents, resets for refs.</summary>
internal sealed class FastImportWriter(Stream output)
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly byte[] _buffer = new byte[1 << 20];
    private int _length;

    public void Commit(string reference, int mark, long time, string message, int? from, int? merge, IEnumerable<(string Path, string Content)> files)
    {
        Line($"commit {reference}");
        Line($"mark :{mark}");
        var signature = $"Alice Example <alice@example.com> {time.ToString(CultureInfo.InvariantCulture)} +0000";
        Line($"author {signature}");
        Line($"committer {signature}");
        Data(message);
        if (from is { } parent)
        {
            Line($"from :{parent}");
        }

        if (merge is { } other)
        {
            Line($"merge :{other}");
        }

        foreach (var (path, content) in files)
        {
            Line($"M 100644 inline {path}");
            Data(content);
        }

        Line(string.Empty);
    }

    public void Reset(string reference, int mark)
    {
        Line($"reset {reference}");
        Line($"from :{mark}");
        Line(string.Empty);
    }

    public void Flush()
    {
        output.Write(_buffer, 0, _length);
        output.Flush();
        _length = 0;
    }

    private void Data(string content)
    {
        var bytes = Utf8.GetBytes(content);
        Line($"data {bytes.Length.ToString(CultureInfo.InvariantCulture)}");
        Write(bytes);
        Write("\n"u8);
    }

    private void Line(string text)
    {
        Write(Utf8.GetBytes(text));
        Write("\n"u8);
    }

    private void Write(ReadOnlySpan<byte> bytes)
    {
        if (_length + bytes.Length > _buffer.Length)
        {
            output.Write(_buffer, 0, _length);
            _length = 0;
            if (bytes.Length > _buffer.Length)
            {
                output.Write(bytes);
                return;
            }
        }

        bytes.CopyTo(_buffer.AsSpan(_length));
        _length += bytes.Length;
    }
}
