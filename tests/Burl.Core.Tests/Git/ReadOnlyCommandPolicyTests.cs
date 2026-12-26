using Burl.Core.Git;

namespace Burl.Core.Tests.Git;

public sealed class ReadOnlyCommandPolicyTests
{
    [Theory]
    [InlineData("status --porcelain=v2 -z --branch")]
    [InlineData("diff -U0 HEAD -- a.txt")]
    [InlineData("log --format=%H -z --topo-order")]
    [InlineData("show HEAD:a.txt")]
    [InlineData("cat-file --batch")]
    [InlineData("cat-file --batch-check")]
    [InlineData("hash-object -- a.txt -w")]
    [InlineData("sparse-checkout check-rules -z")]
    [InlineData("ls-tree -z -l HEAD")]
    [InlineData("ls-files -z --others --exclude-standard")]
    [InlineData("blame --porcelain a.txt")]
    [InlineData("check-ignore --stdin")]
    [InlineData("check-attr working-tree-encoding -- a.txt")]
    [InlineData("for-each-ref --format=%(refname)")]
    [InlineData("rev-parse --show-toplevel")]
    [InlineData("rev-list --count HEAD")]
    [InlineData("merge-base main feature")]
    [InlineData("stash list")]
    [InlineData("submodule status")]
    [InlineData("worktree list --porcelain")]
    [InlineData("config --get diff.algorithm")]
    [InlineData("config --get --type=path -z commit.template")]
    [InlineData("config --list --show-origin -z")]
    [InlineData("var GIT_COMMITTER_IDENT")]
    [InlineData("symbolic-ref --quiet HEAD")]
    [InlineData("version")]
    [InlineData("diff -- --output=file-named-like-an-option")]
    public void Validate_AllowsReadOnlyCommands(string command) =>
        Should.NotThrow(() => ReadOnlyCommandPolicy.Validate(Request(command)));

    [Theory]
    [InlineData("commit -m x")]
    [InlineData("add a.txt")]
    [InlineData("checkout main")]
    [InlineData("reset --hard")]
    [InlineData("fetch")]
    [InlineData("push")]
    [InlineData("gc")]
    [InlineData("update-index --refresh")]
    [InlineData("stash")]
    [InlineData("stash push")]
    [InlineData("stash pop")]
    [InlineData("submodule update --init")]
    [InlineData("worktree add ../other")]
    [InlineData("var")]
    [InlineData("var -l")]
    [InlineData("symbolic-ref HEAD")]
    [InlineData("symbolic-ref HEAD refs/heads/other")]
    [InlineData("symbolic-ref --quiet HEAD refs/heads/other")]
    [InlineData("symbolic-ref --delete HEAD")]
    [InlineData("config user.name x")]
    [InlineData("config --add x.y z")]
    [InlineData("config --unset x.y")]
    [InlineData("config --get x.y --file other")]
    [InlineData("config --list x.y")]
    [InlineData("config --get")]
    [InlineData("config")]
    [InlineData("diff --output=patch.diff")]
    [InlineData("log -p --output patch.diff")]
    [InlineData("status --ignore-submodules=none")]
    [InlineData("diff --ignore-submodules")]
    [InlineData("diff --ext-diff")]
    [InlineData("show --textconv HEAD:a.txt")]
    [InlineData("cat-file --filters HEAD:a.txt")]
    [InlineData("hash-object a.txt")]
    [InlineData("hash-object -w -- a.txt")]
    [InlineData("hash-object -w --stdin")]
    [InlineData("sparse-checkout set in")]
    [InlineData("-c core.fsmonitor=x status")]
    [InlineData("--git-dir=/elsewhere status")]
    public void Validate_RejectsCommandsThatWriteOrRunPrograms(string command) =>
        Should.Throw<GitCommandNotAllowedException>(() => ReadOnlyCommandPolicy.Validate(Request(command)))
            .Message.ShouldContain("read-only");

    [Theory]
    [InlineData("diff", true)]
    [InlineData("show", true)]
    [InlineData("log", true)]
    [InlineData("status", false)]
    [InlineData("cat-file", false)]
    public void NeedsNoExternalDiff_CoversEveryCommandThatPrintsPatches(string subcommand, bool expected) =>
        ReadOnlyCommandPolicy.NeedsNoExternalDiff(subcommand).ShouldBe(expected);

    private static GitRequest Request(string command) => new(".", command.Split(' '));
}
