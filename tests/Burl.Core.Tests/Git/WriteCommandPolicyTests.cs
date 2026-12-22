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
    [InlineData("fetch --progress --no-recurse-submodules origin")]
    [InlineData("stash push --quiet")]
    [InlineData("stash push --quiet --include-untracked --message -wip")]
    [InlineData("stash apply --quiet --index stash@{1}")]
    [InlineData("stash pop --quiet stash@{0}")]
    [InlineData("stash drop --quiet stash@{2}")]
    [InlineData("fetch --progress --no-recurse-submodules --all")]
    [InlineData("pull --progress --no-recurse-submodules")]
    [InlineData("pull --progress --no-recurse-submodules --ff-only")]
    [InlineData("pull --progress --no-recurse-submodules --no-rebase")]
    [InlineData("pull --progress --no-recurse-submodules --rebase")]
    [InlineData("push --progress --porcelain --no-recurse-submodules origin refs/heads/main:refs/heads/main")]
    [InlineData("push --progress --porcelain --no-recurse-submodules --set-upstream origin refs/heads/a:refs/heads/a")]
    [InlineData("push --progress --porcelain --no-recurse-submodules --force-with-lease --force-if-includes origin refs/heads/a:refs/heads/a")]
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
    [InlineData("fetch origin")]
    [InlineData("stash")]
    [InlineData("stash clear")]
    [InlineData("stash push --quiet --message")]
    [InlineData("stash push --quiet -- a.txt")]
    [InlineData("stash apply --quiet --index")]
    [InlineData("stash drop --quiet -q")]
    [InlineData("stash pop --quiet stash@{0} stash@{1}")]
    [InlineData("fetch --progress --no-recurse-submodules --upload-pack=evil origin")]
    [InlineData("fetch --progress --no-recurse-submodules origin main")]
    [InlineData("fetch --progress --no-recurse-submodules --all origin")]
    [InlineData("pull --progress --no-recurse-submodules origin main")]
    [InlineData("pull --progress --no-recurse-submodules --rebase=interactive")]
    [InlineData("push --progress --porcelain --no-recurse-submodules --force origin refs/heads/a:refs/heads/a")]
    [InlineData("push --progress --porcelain --no-recurse-submodules --force-with-lease origin refs/heads/a:refs/heads/a")]
    [InlineData("push --progress --porcelain --no-recurse-submodules --receive-pack=evil origin refs/heads/a")]
    [InlineData("push --progress --porcelain --no-recurse-submodules --mirror origin")]
    [InlineData("push --progress --porcelain --no-recurse-submodules origin")]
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
