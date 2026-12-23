using Burl.Core.Git;

namespace Burl.Core.Tests.Git;

public sealed class GitRequestTests
{
    [Fact]
    public void ToString_HidesTheCredentialsOfAUrl() =>
        new GitRequest("/", "clone", "https://alice:secret@example.com/repo.git", "/work/my repo").ToString()
            .ShouldBe("git clone https://example.com/repo.git \"/work/my repo\"");
}
