using Burl.Core.Git;

namespace Burl.Core.Tests.Git;

public sealed class WriteCommandPolicyTests
{
    [Theory]
    [InlineData("commit --quiet --cleanup=whitespace --file=-")]
    [InlineData("commit --quiet --cleanup=whitespace --amend --file=-")]
    [InlineData("apply --cached --unidiff-zero --whitespace=nowarn -")]
    [InlineData("apply --cached --unidiff-zero --whitespace=nowarn --reverse -")]
    [InlineData("switch --quiet --no-guess topic")]
    [InlineData("switch --quiet --detach 0123abc")]
    [InlineData("switch --quiet --no-track --create topic main")]
    [InlineData("switch --quiet --track --create topic refs/remotes/origin/topic")]
    [InlineData("branch --no-track topic main")]
    [InlineData("branch --track topic origin/topic")]
    [InlineData("branch --delete topic")]
    [InlineData("branch --delete --force topic")]
    [InlineData("branch --move topic renamed")]
    [InlineData("branch --move --force topic Topic")]
    [InlineData("fetch --progress --no-recurse-submodules origin")]
    [InlineData("stash push")]
    [InlineData("merge --no-edit refs/heads/topic")]
    [InlineData("merge --abort")]
    [InlineData("rebase refs/heads/main")]
    [InlineData("rebase --interactive --no-autosquash --empty=drop 0123456789abcdef0123456789abcdef01234567")]
    [InlineData("rebase --interactive --no-autosquash --empty=drop --root")]
    [InlineData("rebase --interactive --no-autosquash --empty=keep 0123456789abcdef0123456789abcdef01234567")]
    [InlineData("rebase --interactive --no-autosquash --empty=keep --root")]
    [InlineData("commit-tree -F - -p 0123456789abcdef0123456789abcdef01234567 0123456789abcdef0123456789abcdef01234567^{tree}")]
    [InlineData("rebase --continue")]
    [InlineData("rebase --skip")]
    [InlineData("rebase --abort")]
    [InlineData("rebase --quit")]
    [InlineData("stash push --include-untracked --message -wip")]
    [InlineData("stash apply --quiet --index stash@{1}")]
    [InlineData("stash pop --quiet stash@{0}")]
    [InlineData("stash drop --quiet stash@{2}")]
    [InlineData("stash store --quiet --message autostash 0123456789abcdef0123456789abcdef01234567")]
    [InlineData("update-ref MERGE_AUTOSTASH 0123456789abcdef0123456789abcdef01234567")]
    [InlineData("update-ref -d MERGE_AUTOSTASH 0123456789abcdef0123456789abcdef01234567")]
    [InlineData("fetch --progress --no-recurse-submodules --all")]
    [InlineData("pull --progress --no-recurse-submodules")]
    [InlineData("pull --progress --no-recurse-submodules --ff-only")]
    [InlineData("pull --progress --no-recurse-submodules --no-rebase")]
    [InlineData("pull --progress --no-recurse-submodules --rebase")]
    [InlineData("push --progress --porcelain --no-recurse-submodules origin refs/heads/main:refs/heads/main")]
    [InlineData("push --progress --porcelain --no-recurse-submodules --set-upstream origin refs/heads/a:refs/heads/a")]
    [InlineData("push --progress --porcelain --no-recurse-submodules --force-with-lease --force-if-includes origin refs/heads/a:refs/heads/a")]
    [InlineData("push --progress --porcelain --no-recurse-submodules --set-upstream --force-with-lease --force-if-includes origin refs/heads/a:refs/heads/a")]
    [InlineData("reset --quiet --soft 0123456789abcdef0123456789abcdef01234567")]
    [InlineData("fetch --quiet --no-recurse-submodules --no-write-fetch-head --all")]
    [InlineData("fetch --quiet --no-recurse-submodules --no-write-fetch-head origin")]
    [InlineData("reset --quiet --mixed 0123456789abcdef0123456789abcdef01234567")]
    [InlineData("reset --quiet --keep 0123456789abcdef0123456789abcdef01234567")]
    [InlineData("update-index -q --refresh")]
    [InlineData("cherry-pick 0123456789abcdef0123456789abcdef01234567")]
    [InlineData("cherry-pick --continue")]
    [InlineData("cherry-pick --skip")]
    [InlineData("cherry-pick --abort")]
    [InlineData("revert --no-edit 0123456789abcdef0123456789abcdef01234567")]
    [InlineData("revert --continue")]
    [InlineData("revert --skip")]
    [InlineData("revert --abort")]
    [InlineData("tag --no-sign v1 0123456789abcdef0123456789abcdef01234567")]
    [InlineData("tag --annotate --cleanup=whitespace --file=- v1 0123456789abcdef0123456789abcdef01234567")]
    [InlineData("tag --delete v1")]
    [InlineData("clone --progress --no-recurse-submodules https://example.com/repo.git /work/repo")]
    [InlineData("init --quiet /work/repo")]
    [InlineData("config --local core.checkStat minimal")]
    public void Validate_AllowsTheWriteCommandShapes(string command) =>
        Should.NotThrow(() => WriteCommandPolicy.Validate(Write(command)));

    [Theory]
    [InlineData("add a.txt")]
    [InlineData("add --all")]
    [InlineData("add --all --")]
    [InlineData("add -A -- a.txt")]
    [InlineData("add --update")]
    [InlineData("add --update --all -- a.txt")]
    [InlineData("add --all --force -- a.txt")]
    [InlineData("reset --hard")]
    [InlineData("reset --quiet --hard HEAD~1")]
    [InlineData("update-index --refresh")]
    [InlineData("update-index -q --refresh a.txt")]
    [InlineData("update-index -q --really-refresh")]
    [InlineData("rm --quiet --cached")]
    [InlineData("rm --quiet -- a.txt")]
    [InlineData("rm --quiet --cached --force -- a.txt")]
    [InlineData("cherry-pick")]
    [InlineData("cherry-pick --no-commit HEAD")]
    [InlineData("cherry-pick HEAD HEAD~1")]
    [InlineData("cherry-pick --quit")]
    [InlineData("revert HEAD")]
    [InlineData("revert --no-edit HEAD HEAD~1")]
    [InlineData("tag v1")]
    [InlineData("tag --no-sign v1")]
    [InlineData("tag --force v1 HEAD")]
    [InlineData("tag --no-sign --force HEAD")]
    [InlineData("tag --delete v1 v2")]
    [InlineData("clone https://example.com/repo.git /work/repo")]
    [InlineData("clone --progress --no-recurse-submodules --upload-pack=evil /work/repo")]
    [InlineData("clone --progress --no-recurse-submodules https://example.com/repo.git /work/repo --config=core.fsmonitor=evil")]
    [InlineData("clone --progress --no-recurse-submodules https://example.com/repo.git")]
    [InlineData("init --quiet")]
    [InlineData("init --quiet --template=/evil")]
    [InlineData("init --quiet --separate-git-dir=/x /work/repo")]
    [InlineData("reset --quiet --soft")]
    [InlineData("reset --quiet --soft --hard")]
    [InlineData("reset --quiet --soft HEAD~1 a.txt")]
    [InlineData("reset --soft HEAD~1")]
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
    [InlineData("switch --quiet --create topic main")]
    [InlineData("switch --quiet --no-track --create topic")]
    [InlineData("switch --quiet --no-track --force-create topic main")]
    [InlineData("switch --quiet --no-track --create topic main --force")]
    [InlineData("branch --no-track topic")]
    [InlineData("branch --no-track -f main")]
    [InlineData("branch --no-track topic main --force")]
    [InlineData("branch --delete --remotes origin/topic")]
    [InlineData("branch --move --force topic main")]
    [InlineData("branch --move --force topic topic")]
    [InlineData("branch --move topic")]
    [InlineData("branch topic")]
    [InlineData("fetch origin")]
    [InlineData("stash")]
    [InlineData("merge refs/heads/topic")]
    [InlineData("merge --no-edit --strategy=ours refs/heads/topic")]
    [InlineData("merge --no-edit")]
    [InlineData("rebase --interactive refs/heads/main")]
    [InlineData("rebase --exec=make refs/heads/main")]
    [InlineData("rebase --interactive --no-autosquash --empty=drop")]
    [InlineData("rebase --interactive --no-autosquash --empty=drop --exec=make")]
    [InlineData("rebase --interactive --no-autosquash --empty=stop refs/heads/main")]
    [InlineData("commit-tree -F - -p 0123456789abcdef0123456789abcdef01234567")]
    [InlineData("commit-tree -F message -p 0123456789abcdef0123456789abcdef01234567 0123456789abcdef0123456789abcdef01234567^{tree}")]
    [InlineData("rebase refs/heads/main topic")]
    [InlineData("checkout main")]
    [InlineData("checkout --ours")]
    [InlineData("checkout --force -- a.txt")]
    [InlineData("stash clear")]
    [InlineData("stash push --message")]
    [InlineData("stash push -- a.txt")]
    [InlineData("stash apply --quiet --index")]
    [InlineData("stash drop --quiet -q")]
    [InlineData("stash pop --quiet stash@{0} stash@{1}")]
    [InlineData("stash store --quiet --message other 0123456789abcdef0123456789abcdef01234567")]
    [InlineData("stash store 0123456789abcdef0123456789abcdef01234567")]
    [InlineData("merge --quit")]
    [InlineData("update-ref refs/heads/main 0123456789abcdef0123456789abcdef01234567")]
    [InlineData("update-ref HEAD 0123456789abcdef0123456789abcdef01234567")]
    [InlineData("update-ref -d MERGE_AUTOSTASH")]
    [InlineData("update-ref -d refs/heads/main 0123456789abcdef0123456789abcdef01234567")]
    [InlineData("fetch --progress --no-recurse-submodules --upload-pack=evil origin")]
    [InlineData("fetch --progress --no-recurse-submodules origin main")]
    [InlineData("fetch --progress --no-recurse-submodules --all origin")]
    [InlineData("fetch --quiet --no-recurse-submodules --no-write-fetch-head origin main")]
    [InlineData("pull --progress --no-recurse-submodules origin main")]
    [InlineData("pull --progress --no-recurse-submodules --rebase=interactive")]
    [InlineData("push --progress --porcelain --no-recurse-submodules --force origin refs/heads/a:refs/heads/a")]
    [InlineData("push --progress --porcelain --no-recurse-submodules --force-with-lease origin refs/heads/a:refs/heads/a")]
    [InlineData("push --progress --porcelain --no-recurse-submodules --set-upstream --force-with-lease origin refs/heads/a:refs/heads/a")]
    [InlineData("push --progress --porcelain --no-recurse-submodules --receive-pack=evil origin refs/heads/a")]
    [InlineData("push --progress --porcelain --no-recurse-submodules --mirror origin")]
    [InlineData("push --progress --porcelain --no-recurse-submodules origin")]
    [InlineData("config user.name x")]
    [InlineData("status")]
    [InlineData("add --all -- a.txt")]
    [InlineData("reset --quiet -- a.txt")]
    public void Validate_RejectsEverythingElse(string command) =>
        Should.Throw<GitCommandNotAllowedException>(() => WriteCommandPolicy.Validate(Write(command)));

    [Theory]
    [InlineData("add --all")]
    [InlineData("add --all --sparse")]
    [InlineData("add --all --force")]
    [InlineData("add --update")]
    [InlineData("reset --quiet")]
    [InlineData("rm --quiet --cached")]
    [InlineData("restore --worktree")]
    [InlineData("checkout --ours")]
    [InlineData("checkout --theirs")]
    [InlineData("stash push --include-untracked")]
    [InlineData("stash push --include-untracked --message -wip")]
    public void Validate_PathsComeFromStandardInput(string command)
    {
        string[] arguments = [.. command.Split(' '), .. WriteCommandPolicy.PathArguments];
        var request = new GitRequest(".", arguments) { Writes = true };

        Should.NotThrow(() => WriteCommandPolicy.Validate(request with { StandardInputPaths = ["a.txt", "--force", "dir"] }));

        // Without a path these commands would change all files.
        GitRequest[] refused =
        [
            request,
            request with { StandardInputPaths = [] },
            request with { StandardInputPaths = ["a.txt", ""] },
            request with { StandardInputPaths = ["a.txt\0b.txt"] },
            request with { StandardInputPaths = ["a.txt"], StandardInput = new MemoryStream() },
            new GitRequest(".", command.Split(' ')) { Writes = true, StandardInputPaths = ["a.txt"] },
            new GitRequest(".", [.. arguments, "a.txt"]) { Writes = true, StandardInputPaths = ["a.txt"] },
        ];
        foreach (var other in refused)
        {
            Should.Throw<GitCommandNotAllowedException>(() => WriteCommandPolicy.Validate(other));
        }
    }

    [Fact]
    public void Validate_RejectsPathsForACommandWithoutThem() =>
        Should.Throw<GitCommandNotAllowedException>(() => WriteCommandPolicy.Validate(Write("merge --abort") with { StandardInputPaths = ["a.txt"] }));

    [Fact]
    public void Validate_RejectsARequestNotMarkedAsAWrite() =>
        Should.Throw<GitCommandNotAllowedException>(() => WriteCommandPolicy.Validate(new GitRequest(".", "add", "--all", "--", "a.txt")))
            .Message.ShouldContain("not marked as a write");

    [Fact]
    public void ReadOnlyPolicy_StillRejectsWriteCommands() =>
        Should.Throw<GitCommandNotAllowedException>(() => ReadOnlyCommandPolicy.Validate(Write("add --all -- a.txt")));

    private static GitRequest Write(string command) => new(".", command.Split(' ')) { Writes = true };
}
