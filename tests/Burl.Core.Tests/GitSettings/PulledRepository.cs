using Burl.Testing;

namespace Burl.Core.Tests.GitSettings;

/// <summary>
/// A repository one commit ahead of its upstream and one behind it. It has a local change in a binary file that
/// <c>.gitattributes</c> calls text.
/// </summary>
internal sealed class PulledRepository : IDisposable
{
    private readonly string _upstream = Directory.CreateTempSubdirectory("burl-upstream-").FullName;
    private readonly TestRepository _repository = TestRepository.Create();

    /// <param name="binary">The local content of the binary file.</param>
    public PulledRepository(byte[] binary)
    {
        GitCli.Expect(_upstream, null, "init", "--quiet", "--bare", "--initial-branch", "main");
        _repository.WriteFile(".gitattributes", "* text\n").WriteFile("data.bin", [0, 7, 0]).WriteFile("a.txt", "a\n");
        var first = _repository.Commit("First");
        _repository.Git("remote", "add", "origin", _upstream);
        _repository.WriteFile("theirs.txt", "theirs\n").Commit("Theirs");
        _repository.Git("push", "--quiet", "--set-upstream", "origin", "main");
        _repository.Git("reset", "--quiet", "--hard", first);
        _repository.WriteFile("ours.txt", "ours\n").Commit("Ours");
        _repository.WriteFile("data.bin", binary);
    }

    public string Path => _repository.Path;

    public byte[] Binary => File.ReadAllBytes(_repository.FullPath("data.bin"));

    public void Dispose()
    {
        _repository.Dispose();
        TestDirectory.Delete(_upstream);
    }
}
