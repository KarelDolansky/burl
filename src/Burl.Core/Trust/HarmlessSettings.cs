using System.Collections.Frozen;
using Burl.Core.Parsing;
using Burl.Core.Remotes;

namespace Burl.Core.Trust;

/// <summary>
/// The allowlist of repository-local settings that cannot make a write run a program or send the user's credentials
/// elsewhere. Everything else keeps writes off until the user trusts the repository, so a setting Burl does not know,
/// or that a newer git adds, is asked about instead of missed.
/// </summary>
internal static class HarmlessSettings
{
    /// <summary>Sections that only change how git prints, that only other tools read, or whose unknown keys git itself refuses.</summary>
    private static readonly FrozenSet<string> Sections = Set("advice", "blame", "color", "column", "difftool", "extensions", "gitflow", "grep", "gui", "log", "mergetool", "status");

    /// <summary>Variables whose value does not matter, as <c>section.variable</c> or, with a subsection, <c>section.*.variable</c>.</summary>
    private static readonly FrozenSet<string> Variables = Set(
        "am.threeway", "apply.ignorewhitespace", "apply.whitespace",
        "author.email", "author.name",
        "branch.autosetupmerge", "branch.autosetuprebase", "branch.sort", "branch.*.description", "branch.*.merge",
        "checkout.defaultremote", "checkout.guess", "checkout.thresholdforparallelism", "checkout.workers",
        "commit.cleanup", "commit.gpgsign", "commit.status", "commit.template", "commit.verbose",
        "commitgraph.changedpaths", "commitgraph.generationversion", "commitgraph.maxnewfilters", "commitgraph.readchangedpaths",
        "committer.email", "committer.name",
        "core.abbrev", "core.attributesfile", "core.autocrlf", "core.bare", "core.bigfilethreshold", "core.checkroundtripencoding",
        "core.checkstat", "core.commentchar", "core.commentstring", "core.commitgraph", "core.compression", "core.configlocktimeout",
        "core.createobject",
        "core.deltabasecachelimit", "core.eol", "core.excludesfile", "core.filemode", "core.filesreflocktimeout", "core.fscache",
        "core.fsync", "core.fsyncmethod", "core.fsyncobjectfiles", "core.hidedotfiles", "core.ignorecase", "core.ignorestat",
        "core.lockfilepid", "core.logallrefupdates", "core.longpaths", "core.loosecompression", "core.maxtreedepth", "core.multipackindex",
        "core.notesref", "core.packedgitlimit", "core.packedgitwindowsize", "core.packedrefstimeout", "core.precomposeunicode",
        "core.preloadindex", "core.protecthfs", "core.protectntfs", "core.quotepath", "core.repositoryformatversion",
        "core.safecrlf", "core.sharedrepository", "core.sparsecheckout", "core.sparsecheckoutcone", "core.splitindex",
        "core.symlinks", "core.trustctime", "core.untrackedcache", "core.usenanosec", "core.usereplacerefs", "core.warnambiguousrefs",
        "core.whitespace", "core.worktree",
        "credential.interactive", "credential.usehttppath", "credential.username", "credential.*.usehttppath", "credential.*.username",
        "diff.algorithm", "diff.autorefreshindex", "diff.colormoved", "diff.colormovedws", "diff.context", "diff.dirstat",
        "diff.guitool", "diff.ignoresubmodules", "diff.indentheuristic", "diff.interhunkcontext", "diff.mnemonicprefix", "diff.noprefix",
        "diff.orderfile", "diff.relative", "diff.renamelimit", "diff.renames", "diff.statgraphwidth", "diff.submodule",
        "diff.suppressblankempty", "diff.tool", "diff.wordregex", "diff.wserrorhighlight",
        "diff.*.algorithm", "diff.*.binary", "diff.*.cachetextconv", "diff.*.funcname", "diff.*.wordregex", "diff.*.xfuncname",
        "feature.experimental", "feature.manyfiles",
        "fetch.all", "fetch.fsckobjects", "fetch.negotiationalgorithm", "fetch.output", "fetch.parallel", "fetch.prune",
        "fetch.prunetags", "fetch.showforcedupdates", "fetch.unpacklimit", "fetch.writecommitgraph",
        "filter.*.required",
        "gc.aggressivedepth", "gc.aggressivewindow", "gc.auto", "gc.autodetach", "gc.autopacklimit", "gc.bigpackthreshold",
        "gc.cruftpacks", "gc.logexpiry", "gc.maxcruftsize", "gc.packrefs", "gc.pruneexpire", "gc.reflogexpire",
        "gc.reflogexpireunreachable", "gc.rerereresolved", "gc.rerereunresolved", "gc.worktreepruneexpire",
        "gc.writecommitgraph", "gc.*.reflogexpire", "gc.*.reflogexpireunreachable",
        "gpg.format", "gpg.mintrustlevel", "gpg.ssh.allowedsignersfile", "gpg.ssh.revocationfile",
        "http.extraheader", "http.keepalivecount", "http.keepaliveidle", "http.keepaliveinterval", "http.lowspeedlimit", "http.lowspeedtime",
        "http.maxretries", "http.maxretrytime", "http.postbuffer", "http.retryafter", "http.retrystatuscodes", "http.version",
        "http.*.extraheader",
        "i18n.commitencoding", "i18n.logoutputencoding",
        "index.maxpathlen", "index.recordendofindexentries", "index.recordoffsettable", "index.skiphash", "index.sparse", "index.threads", "index.version",
        "init.defaultbranch",
        "lfs.repositoryformatversion", "lfs.*.access", "lfs.*.locksverify",
        "maintenance.auto", "maintenance.autodetach", "maintenance.strategy", "maintenance.*.auto", "maintenance.*.batchsize",
        "maintenance.*.enabled", "maintenance.*.schedule", "maintenance.*.splitfactor",
        "merge.autostash", "merge.branchdesc", "merge.conflictstyle", "merge.directoryrenames", "merge.ff", "merge.guitool", "merge.log",
        "merge.renamelimit", "merge.renames", "merge.renormalize", "merge.stat", "merge.suppressdest", "merge.tool", "merge.verbosity",
        "merge.verifysignatures", "merge.*.name", "merge.*.recursive",
        "notes.displayref", "notes.mergestrategy", "notes.rewritemode", "notes.rewriteref", "notes.*.mergestrategy",
        "pack.allowpackreuse", "pack.compression", "pack.deltacachelimit", "pack.deltacachesize", "pack.depth", "pack.indexversion",
        "pack.island", "pack.packsizelimit", "pack.threads", "pack.usebitmaps", "pack.usepathwalk", "pack.usesparse", "pack.window",
        "pack.windowmemory", "pack.writebitmaphashcache", "pack.writebitmaplookuptable", "pack.writereverseindex",
        "protocol.version",
        "pull.autostash", "pull.ff",
        "push.autosetupremote", "push.default", "push.followtags", "push.gpgsign", "push.negotiate", "push.pushoption",
        "push.recursesubmodules", "push.usebitmaps", "push.useforceifincludes",
        "rebase.abbreviatecommands", "rebase.autosquash", "rebase.autostash", "rebase.backend", "rebase.forkpoint",
        "rebase.maxlabellength", "rebase.missingcommitscheck", "rebase.rebasemerges", "rebase.reschedulefailedexec",
        "rebase.stat", "rebase.updaterefs",
        "receive.fsckobjects", "receive.unpacklimit",
        "remote.*.fetch", "remote.*.followremotehead", "remote.*.mirror", "remote.*.negotiationinclude",
        "remote.*.negotiationrestrict", "remote.*.partialclonefilter", "remote.*.promisor",
        "remote.*.prune", "remote.*.prunetags", "remote.*.push", "remote.*.serveroption", "remote.*.skipdefaultupdate",
        "remote.*.skipfetchall", "remote.*.tagopt",
        "repack.midxmustcontaincruft", "repack.midxnewlayerthreshold", "repack.midxsplitfactor", "repack.updateserverinfo",
        "repack.usedeltabaseoffset", "repack.usedeltaislands", "repack.writebitmaps",
        "replay.refaction",
        "rerere.autoupdate", "rerere.enabled", "rerere.locktimeout",
        "revert.reference",
        "stash.index", "stash.showincludeuntracked", "stash.showpatch", "stash.showstat",
        "submodule.active", "submodule.alternateerrorstrategy", "submodule.alternatelocation", "submodule.fetchjobs",
        "submodule.propagatebranches", "submodule.recurse",
        "submodule.*.active", "submodule.*.branch", "submodule.*.fetchrecursesubmodules", "submodule.*.ignore",
        "submodule.*.shallow", "submodule.*.url",
        "tag.forcesignannotated", "tag.gpgsign", "tag.sort",
        "transfer.advertisesid", "transfer.credentialsinurl", "transfer.fsckobjects", "transfer.hiderefs", "transfer.unpacklimit",
        "user.email", "user.name", "user.signingkey", "user.useconfigonly",
        "versionsort.suffix",
        "worktree.guessremote", "worktree.userelativepaths");

    /// <summary>Steps of a rebase that git does itself, with their short forms (every one but <c>exec</c>).</summary>
    private static readonly FrozenSet<string> TodoCommands = Set(
        "pick", "p", "reword", "r", "edit", "e", "squash", "s", "fixup", "f", "break", "b", "drop", "d", "label", "l", "reset", "t",
        "merge", "m", "update-ref", "u", "noop");

    /// <param name="entry">A setting of the repository.</param>
    /// <param name="remotes">Names of the remotes the whole config defines.</param>
    public static bool Contains(ConfigEntry entry, IReadOnlySet<string> remotes)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(remotes);

        var (section, subsection, variable) = ConfigKey.Split(entry.Key);

        // An empty value names no program. An empty remote URL clears the earlier ones, so git looks for the remote elsewhere.
        if (entry.Value is { Length: 0 })
        {
            return section != "remote";
        }

        if (Sections.Contains(section) || Variables.Contains(subsection is null ? $"{section}.{variable}" : $"{section}.*.{variable}"))
        {
            return true;
        }

        var value = entry.Value ?? "true";
        return (section, variable) switch
        {
            // Names git's own variables never use: metadata of editors and hosting tools ("vscode-merge-base", "gh-resolved").
            ("branch" or "remote", _) when subsection is not null && variable.Contains('-', StringComparison.Ordinal) => true,

            ("branch", "remote" or "pushremote") when subsection is not null => value == "." || remotes.Contains(value) || RemoteUrl.IsNetwork(value),
            ("remote", "pushdefault") when subsection is null => remotes.Contains(value) || RemoteUrl.IsNetwork(value),
            ("remote", "url" or "pushurl") when subsection is not null => RemoteUrl.IsNetwork(value),

            // An interactive rebase runs an editor on its list, and the list can name commands.
            ("pull", "rebase") when subsection is null => IsPlainRebase(value),
            ("branch", "rebase") when subsection is not null => IsPlainRebase(value),

            ("core", "fsmonitor") => ConfigKey.IsBoolean(value),
            ("submodule", "update") when subsection is not null => value is "checkout" or "merge" or "rebase" or "none",
            ("protocol", "allow") => value.Equals("never", StringComparison.OrdinalIgnoreCase) || subsection is "file" or "git" or "http" or "https" or "ssh",
            _ => false,
        };
    }

    /// <summary>Whether a line of a rebase's todo list does nothing but git's own steps (no <c>exec</c>, no unknown command).</summary>
    public static bool IsHarmlessTodoLine(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var text = line.Trim();
        return text.Length == 0 || text[0] == '#' || TodoCommands.Contains(text.Split((char[])[' ', '\t'], 2)[0]);
    }

    private static bool IsPlainRebase(string value) =>
        ConfigKey.IsBoolean(value) || value is "merges" or "m";

    private static FrozenSet<string> Set(params string[] values) => values.ToFrozenSet(StringComparer.Ordinal);
}
