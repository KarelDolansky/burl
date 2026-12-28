using Burl.Core.Parsing;
using Burl.Core.Repositories;
using Burl.Core.Writing;

namespace Burl.Core.Remotes;

/// <summary>
/// How a pull combines the fetched commits with the branch: what <c>git pull</c> does after its own fetch, by the same
/// settings. <c>git pull</c> itself would connect once more and could bring commits that nobody has checked.
/// </summary>
/// <param name="Rebases">The commits of the branch go on top of the fetched ones.</param>
/// <param name="KeepsMerges">A rebase makes the merges of the branch again.</param>
/// <param name="FastForward">What a merge does with a branch that only has to move forward.</param>
internal sealed record PullPlan(bool Rebases, bool KeepsMerges, FastForward FastForward)
{
    /// <summary>What a fetch has noted for the merge. git makes the message of the merge commit from it.</summary>
    public const string Fetched = "FETCH_HEAD";

    /// <param name="config">All settings that hold in the repository.</param>
    /// <param name="branch">The current branch, whose own setting wins.</param>
    /// <param name="mode">What the user chose.</param>
    /// <exception cref="GitRefusedException">A setting has a value that git does not know.</exception>
    public static PullPlan Read(IReadOnlyList<ConfigEntry> config, string branch, PullMode mode)
    {
        var rebase = Last(config, $"branch.{branch}.rebase") ?? Last(config, "pull.rebase");
        var fastForward = Last(config, "pull.ff") is { } setting ? FastForwardOf(setting) : FastForward.AsConfigured;
        if (mode != PullMode.Default)
        {
            // The choice of the user is more than pull.ff=only.
            return new PullPlan(mode == PullMode.Rebase, KeepsMerges: false, fastForward == FastForward.Only ? FastForward.Allowed : fastForward);
        }

        if (rebase is null && fastForward == FastForward.AsConfigured)
        {
            return new PullPlan(Rebases: false, KeepsMerges: false, FastForward.Only);
        }

        var (rebases, keepsMerges) = rebase is null ? (false, false) : RebaseOf(rebase);
        return new PullPlan(rebases && fastForward != FastForward.Only, keepsMerges, fastForward);
    }

    /// <summary>The same for the merge that is made: one in place of a rebase only moves the branch.</summary>
    public FastForward MergeFastForward => Rebases ? FastForward.Only : FastForward;

    /// <summary>The command for commits that the branch already leads to, or that the user wants to merge.</summary>
    public IReadOnlyList<string> Merge(bool stashes) =>
        ["merge", "--progress", "--no-stat", AutoStashOption(stashes), .. OptionOf(MergeFastForward), Fetched];

    /// <summary>The command that puts the commits after <paramref name="upstream"/> on top of <paramref name="onto"/>.</summary>
    public IReadOnlyList<string> Rebase(string onto, string upstream, bool stashes) =>
        ["rebase", "--no-stat", .. KeepsMerges ? ["--rebase-merges"] : Array.Empty<string>(), AutoStashOption(stashes), "--onto", onto, upstream];

    private static string[] OptionOf(FastForward fastForward) => fastForward switch
    {
        FastForward.Allowed => ["--ff"],
        FastForward.Never => ["--no-ff"],
        FastForward.Only => ["--ff-only"],
        _ => [],
    };

    private static string AutoStashOption(bool stashes) => stashes ? "--autostash" : "--no-autostash";

    private static ConfigEntry? Last(IReadOnlyList<ConfigEntry> config, string key) => config.LastOrDefault(entry => entry.Key == key);

    private static FastForward FastForwardOf(ConfigEntry setting) =>
        setting.Value == "only" ? FastForward.Only
        : RepositoryConfig.Boolean(setting.Value) is { } allowed ? allowed ? FastForward.Allowed : FastForward.Never
        : throw Invalid(setting);

    /// <summary>An interactive rebase whose list of commits nobody edits is a plain one.</summary>
    private static (bool Rebases, bool KeepsMerges) RebaseOf(ConfigEntry setting) =>
        RepositoryConfig.Boolean(setting.Value) is { } rebases ? (rebases, false)
        : setting.Value is "merges" or "m" ? (true, true)
        : setting.Value is "interactive" or "i" ? (true, false)
        : throw Invalid(setting);

    private static GitRefusedException Invalid(ConfigEntry setting) => new($"Nothing was done: the setting '{setting.Key}' has the value '{setting.Value}', which is not supported.");
}
