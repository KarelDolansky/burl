using Burl.Core.Git;

namespace Burl.Core.Tests.Git;

public sealed class WriteCommandPolicyTests
{
    [Theory]
    [InlineData("add --all -- a.txt")]
    [InlineData("add --all -- a.txt dir")]
    [InlineData("add --all -- --force")]
    [InlineData("reset --quiet -- a.txt")]
    [InlineData("restore --worktree -- a.txt")]
    [InlineData("commit --quiet --cleanup=whitespace --file=-")]
    [InlineData("commit --quiet --cleanup=whitespace --amend --file=-")]
    [InlineData("apply --cached --unidiff-zero --whitespace=nowarn -")]
    [InlineData("apply --cached --unidiff-zero --whitespace=nowarn --reverse -")]
    [InlineData("switch --quiet --no-guess topic")]
    [InlineData("switch --quiet --detach 0123abc")]
    [InlineData("branch --no-track topic main")]
    [InlineData("branch --track topic origin/topic")]
    [InlineData("branch --delete topic")]
    [InlineData("branch --delete --force topic")]
    [InlineData("branch --move topic renamed")]
    public void Validate_AllowsTheWriteCommandShapes(string command) =>
        Should.NotThrow(() => WriteCommandPolicy.Validate(Write(command)));

    [Theory]
    [InlineData("add a.txt")]
    [InlineData("add --all")]
    [InlineData("add --all --")]
    [InlineData("add -A -- a.txt")]
    [InlineData("add --all --force -- a.txt")]
    [InlineData("reset --hard")]
    [InlineData("reset --quiet HEAD -- a.txt")]
    [InlineData("reset --quiet")]
    [InlineData("restore --staged -- a.txt")]
    [InlineData("restore --worktree --source=HEAD -- a.txt")]
    [InlineData("commit -m x")]
    [InlineData("apply -")]
    [InlineData("apply --unidiff-zero --whitespace=nowarn -")]
    [InlineData("apply --cached --unidiff-zero --whitespace=nowarn fix.patch")]
    [InlineData("apply --cached --unidiff-zero --whitespace=nowarn --directory=x -")]
    [InlineData("commit --quiet --cleanup=whitespace --file=- --no-verify")]
    [InlineData("commit --quiet --cleanup=whitespace --amend --file=- --")]
    [InlineData("commit --quiet --cleanup=whitespace --file=message.txt")]
    [InlineData("commit --quiet --cleanup=whitespace --file=- -- a.txt")]
    [InlineData("push")]
    [InlineData("switch topic")]
    [InlineData("switch --quiet --no-guess -c topic")]
    [InlineData("switch --quiet --no-guess --orphan")]
    [InlineData("switch --quiet --no-guess topic main")]
    [InlineData("switch --quiet --detach --force main")]
    [InlineData("branch --no-track topic")]
    [InlineData("branch --no-track -f main")]
    [InlineData("branch --no-track topic main --force")]
    [InlineData("branch --delete --remotes origin/topic")]
    [InlineData("branch --move --force topic main")]
    [InlineData("branch --move topic")]
    [InlineData("branch topic")]
    [InlineData("config user.name x")]
    [InlineData("status")]
    public void Validate_RejectsEverythingElse(string command) =>
        Should.Throw<GitCommandNotAllowedException>(() => WriteCommandPolicy.Validate(Write(command)));

    [Fact]
    public void Validate_RejectsARequestNotMarkedAsAWrite() =>
        Should.Throw<GitCommandNotAllowedException>(() => WriteCommandPolicy.Validate(new GitRequest(".", "add", "--all", "--", "a.txt")))
            .Message.ShouldContain("not marked as a write");

    [Fact]
    public void ReadOnlyPolicy_StillRejectsWriteCommands() =>
        Should.Throw<GitCommandNotAllowedException>(() => ReadOnlyCommandPolicy.Validate(Write("add --all -- a.txt")));

    private static GitRequest Write(string command) => new(".", command.Split(' ')) { Writes = true };
}
