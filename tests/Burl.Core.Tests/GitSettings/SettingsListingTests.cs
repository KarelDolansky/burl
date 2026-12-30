using Burl.Core.GitSettings;
using Burl.Core.Parsing;
using Burl.Core.Tests.Infrastructure;
using Burl.Testing;

namespace Burl.Core.Tests.GitSettings;

/// <summary>What is shown of settings that can contain a password. git lists them from a file as it would from the user's.</summary>
public sealed class SettingsListingTests : IDisposable
{
    private const string Secret = "hidden-word";

    private readonly string _directory = Directory.CreateTempSubdirectory("burl-listing-").FullName;

    public void Dispose() => TestDirectory.Delete(_directory);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("imap.pass", Secret)]
    [InlineData("jira.pat", Secret)]
    [InlineData("bitbucket.pw", Secret)]
    [InlineData("example.dbPwd", Secret)]
    [InlineData("example.accessKey", Secret)]
    [InlineData("sendemail.smtpServerOption", "--passwordeval=echo " + Secret)]
    [InlineData("http.proxy", "socks5://alice:" + Secret + "@proxy.example.com:1080")]
    [InlineData("http.proxy", "socks5h://alice:" + Secret + "@proxy.example.com:1080")]
    [InlineData("http.proxy", "alice:" + Secret + "@proxy.example.com:8080")]
    [InlineData("http.proxy", "alice:" + Secret + "@" + Secret + "/" + Secret + "@proxy.example.com:8080")]
    [InlineData("http.proxy", "http://alice:" + Secret + "/" + Secret + "@proxy.example.com:8080")]
    [InlineData("http.https://example.com/.proxy", "alice:" + Secret + "@proxy.example.com:8080")]
    [InlineData("remote.origin.proxy", "http://alice:a@" + Secret + "@proxy.example.com:8080")]
    [InlineData("remote.origin.url", "ftp://alice:" + Secret + "@example.com/repo.git")]
    [InlineData("remote.origin.url", "ssh://alice:" + Secret + "@example.com/repo.git")]
    [InlineData("remote.origin.url", "svn://alice:" + Secret + "@example.com/repo")]
    [InlineData("remote.origin.url", "https://" + Secret + "@example.com/repo.git")]
    [InlineData("remote.origin.url", "ext::connect-to https://alice:" + Secret + "@example.com/%s")]
    [InlineData("remote.origin.url", "ext::connect-to -u alice:" + Secret + " https://example.com/%s")]
    [InlineData("alias.fetch-all", "!connect-to -u alice:" + Secret + " https://example.com/")]
    [InlineData("alias.publish", "!git push https://alice:" + Secret + "@example.com/repo.git")]
    [InlineData("alias.publish", "push https://alice:" + Secret + "@example.com/repo.git")]
    [InlineData("alias.publish", "-c http.proxy=alice:" + Secret + "@proxy.example.com push")]
    [InlineData("alias.login", "!TOKEN" + Secret + "=1 git fetch")]
    [InlineData("core.sshCommand", "sshpass -p" + Secret + " ssh")]
    [InlineData("core.sshCommand", "sshpass --password " + Secret + " ssh")]
    [InlineData("sendemail.smtpServer", "/usr/bin/msmtp --passwordeval 'echo " + Secret + "'")]
    [InlineData("credential.helper", "!f() { echo " + Secret + "; }; f")]
    [InlineData("http.proxy", "alice@corp.example:" + Secret + "@proxy.example.com:8080")]
    [InlineData("http.proxy", "ORCHARD/alice:" + Secret + "@proxy.example.com:8080")]
    [InlineData("http.proxy", "alice:it's \"" + Secret + "@proxy.example.com:8080")]
    [InlineData("http.proxy", "http://alice:it's \"" + Secret + "@proxy.example.com:8080")]
    [InlineData("http.https://alice:it's" + Secret + "@example.com/.sslVerify", "true")]
    [InlineData("remote.origin.url", "https://alice:it's " + Secret + "@example.com/repo.git")]
    [InlineData("alias.publish", "push https://alice:it's" + Secret + "@example.com/repo.git")]
    [InlineData("sendemail.work.sendmailCmd", "msmtp --passwordeval 'echo " + Secret + "'")]
    [InlineData("sendemail.work.toCmd", "lookup " + Secret)]
    [InlineData("sendemail.work.ccCmd", "lookup " + Secret)]
    [InlineData("sendemail.work.headerCmd", "lookup " + Secret)]
    [InlineData("receive.certNonceSeed", Secret)]
    [InlineData("http.sslKey", "pkcs11:object=key?pin-value=" + Secret)]
    [InlineData("example.connection", "Server=db;Pwd=" + Secret)]
    [InlineData("example.oauth", Secret)]
    [InlineData("example.auth", Secret)]
    [InlineData("example.credential", Secret)]
    [InlineData("example.passcode", Secret)]
    [InlineData("example.pin", Secret)]
    [InlineData("example.key", Secret)]
    [InlineData("example.value", "npm_" + Secret)]
    [InlineData("example.value", "ATATT" + Secret)]
    [InlineData("example.value", "AIza" + Secret)]
    [InlineData("example.value", "pypi-" + Secret + "-" + Secret)]
    [InlineData("example.value", "glrt-" + Secret)]
    [InlineData("example.value", "xapp-1-" + Secret)]
    [InlineData("example.value", "shpat_" + Secret)]
    [InlineData("example.value", "dop_v1_" + Secret)]
    [InlineData("example.value", "whsec_" + Secret)]
    [InlineData("example.value", "tskey-" + Secret)]
    [InlineData("example.value", "ASIA0123456789ABCDEF " + Secret)]
    [InlineData("example.value", "X-Key: " + Secret)]
    [InlineData("example.value", "https://example.com/hook?X-Amz-Signature=" + Secret)]
    [InlineData("example.value", "connect --access_token " + Secret)]
    [InlineData("example.value", "connect \"--password\" " + Secret)]
    [InlineData("example.value", "connect --pass " + Secret)]
    [InlineData("example.value", "connect -u alice@example.com:" + Secret)]
    [InlineData("example.licenseKey", Secret)]
    [InlineData("example.session", Secret)]
    [InlineData("example.value", "dckr_pat_" + Secret)]
    [InlineData("example.value", "AGE-SECRET-KEY-" + Secret)]
    [InlineData("example.value", "SG." + Secret + "-" + Secret)]
    [InlineData("example.value", "hvs." + Secret + "-" + Secret)]
    [InlineData("example.value", "eyJ" + Secret + "-" + Secret)]
    [InlineData("example.value", "-----BEGIN OPENSSH PRIVATE KEY----- " + Secret)]
    [InlineData("example.value", "AccountName=orchard;AccountKey=" + Secret)]
    [InlineData("example.value", "SharedAccessKey=" + Secret)]
    [InlineData("example.value", "Cookie: id=" + Secret)]
    [InlineData("example.value", "X-Auth-Key: " + Secret)]
    [InlineData("example.value", "https://example.com/hook?v=1&sig=" + Secret)]
    [InlineData("example.value", "connect --password " + Secret)]
    [InlineData("example.value", "connect --access-token " + Secret)]
    [InlineData("example.value", "connect --secret-key=" + Secret)]
    [InlineData("example.value", "connect -u alice:" + Secret)]
    [InlineData("example.value", "connect --user=alice:" + Secret)]
    [InlineData("lfs.customtransfer.orchard.args", "--channel " + Secret)]
    [InlineData("example.sessionId", Secret)]
    [InlineData("example.masterKey", Secret)]
    [InlineData("example.creds", Secret)]
    [InlineData("example.cookie", Secret)]
    [InlineData("example.jwt", Secret)]
    [InlineData("example.dbPass2", Secret)]
    [InlineData("url.ftp://alice:" + Secret + "@example.com/.insteadOf", "example:")]
    [InlineData("includeIf.hasconfig:remote.*.url:https://alice:" + Secret + "@example.com/**.path", "more")]
    public async Task ASecretIsNotShown(string key, string value)
    {
        var shown = await ShownAsync(key, value);

        shown.Key.ShouldNotContain(Secret);
        (shown.Value ?? string.Empty).ShouldNotContain(Secret);
    }

    [Theory]
    [InlineData("http.proxy", "socks5://alice:pears@proxy.example.com:1080", "socks5://••••••••@proxy.example.com:1080")]
    [InlineData("http.proxy", "alice:pears@proxy.example.com:8080", "••••••••@proxy.example.com:8080")]
    [InlineData("http.proxy", "http://proxy.example.com:8080", "http://proxy.example.com:8080")]
    [InlineData("remote.origin.url", "ssh://git@example.com/repo.git", "ssh://git@example.com/repo.git")]
    [InlineData("remote.origin.url", "git@example.com:repo.git", "git@example.com:repo.git")]
    [InlineData("remote.origin.url", "https://example.com/team/repo@v2", "https://example.com/team/repo@v2")]
    [InlineData("remote.origin.url", @"C:\Repositories\a@b", @"C:\Repositories\a@b")]
    [InlineData("remote.origin.fetch", "+refs/heads/*:refs/remotes/origin/*", "+refs/heads/*:refs/remotes/origin/*")]
    [InlineData("alias.lg", "log --graph --format='%h %s (%an)'", "log --graph --format='%h %s (%an)'")]
    [InlineData("filter.lfs.clean", "git-lfs clean -- %f", "git-lfs clean -- %f")]
    [InlineData("filter.lfs.process", "git-lfs filter-process", "git-lfs filter-process")]
    [InlineData("credential.helper", "!/usr/bin/gh auth git-credential", "!/usr/bin/gh auth git-credential")]
    [InlineData("core.editor", "code --wait", "code --wait")]
    [InlineData("core.editor", "'C:/Program Files/Editor/editor.exe' -multiInst", "'C:/Program Files/Editor/editor.exe' …")]
    [InlineData("core.pager", "less -FRX", "less …")]
    [InlineData("gpg.program", "/opt/my tools/gpg", "/opt/my tools/gpg")]
    [InlineData("core.hooksPath", "/opt/my tools/hooks", "/opt/my tools/hooks")]
    [InlineData("sendemail.smtpServer", "mail.example.com", "mail.example.com")]
    [InlineData("user.signingKey", "key::ssh-ed25519 AAAA alice@example.com", "key::ssh-ed25519 AAAA alice@example.com")]
    [InlineData("user.signingKey", "sk-ssh-ed25519@openssh.com AAAA", "sk-ssh-ed25519@openssh.com AAAA")]
    [InlineData("user.name", "Basic Smith", "Basic Smith")]
    [InlineData("core.askPass", "/usr/lib/ssh/ssh-askpass", "/usr/lib/ssh/ssh-askpass")]
    [InlineData("credential.credentialStore", "secretservice", "secretservice")]
    [InlineData("transfer.credentialsInUrl", "warn", "warn")]
    [InlineData("http.sslCertPasswordProtected", "true", "true")]
    [InlineData("http.saveCookies", "true", "true")]
    [InlineData("http.cookieFile", "~/.cookies", "~/.cookies")]
    [InlineData("alias.both", "push -u origin main:main", "push -u origin main:main")]
    [InlineData("alias.words", "grep -i token", "grep -i token")]
    [InlineData("alias.first", "push -u git@example.com:team/orchard.git", "push -u git@example.com:team/orchard.git")]
    [InlineData("alias.first", "push -u https://example.com/orchard.git", "push -u https://example.com/orchard.git")]
    [InlineData("alias.sides", "diff -u HEAD:a.txt HEAD:b.txt", "diff -u HEAD:a.txt HEAD:b.txt")]
    [InlineData("example.run", "run -u 1000:1000 -u $UID:$GID -u C:/pears", "run -u 1000:1000 -u $UID:$GID -u C:/pears")]
    [InlineData("branch.main.description", "Set the cookie: only once", "Set the cookie: only once")]
    [InlineData("remote.origin.url", "https://example.com/team/plt-xapp-frame.git", "https://example.com/team/plt-xapp-frame.git")]
    [InlineData("trailer.sign.key", "Signed-off-by: ", "Signed-off-by: ")]
    [InlineData("remote.asia.url", "https://sg.example.com/asian/eyjafjord.git", "https://sg.example.com/asian/eyjafjord.git")]
    [InlineData("core.editor", "\"C:/Program Files (x86)/Editor/editor.exe\" --wait", "\"C:/Program Files (x86)/Editor/editor.exe\" --wait")]
    [InlineData("core.editor", "\"$(echo pears)\" --wait", "…")]
    [InlineData("http.proxy", "alice@corp.example:it's pears@proxy.example.com:8080", "••••••••@proxy.example.com:8080")]
    public async Task WhatIsNoSecretStaysReadable(string key, string value, string expected) => (await ShownAsync(key, value)).Value.ShouldBe(expected);

    [Fact]
    public async Task AVeryLongValueIsNotShown()
    {
        (await ShownAsync("example.text", new string('a', 4096))).Value.ShouldNotBeNull();
        (await ShownAsync("example.text", new string('a', 4097))).Value.ShouldBeNull();
        (await ShownAsync($"url.{new string('a', 5000)}.insteadOf", "example:")).Key.ShouldBe("url.••••••••.insteadof");
    }

    [Theory]
    [InlineData("core.alternateRefsCommand")]
    [InlineData("gc.recentObjectsHook")]
    [InlineData("tar.tar.xz.command")]
    [InlineData("sendemail.sendmailCmd")]
    [InlineData("sendemail.work.sendmailCmd")]
    [InlineData("imap.tunnel")]
    [InlineData("gpg.ssh.defaultKeyCommand")]
    [InlineData("instaweb.httpd")]
    [InlineData("lfs.customTransfer.orchard.path")]
    [InlineData("lfs.extension.orchard.clean")]
    [InlineData("lfs.extension.orchard.smudge")]
    public async Task AProgramIsMarked(string key) => (await ShownAsync(key, "program")).RunsProgram.ShouldBeTrue();

    [Theory]
    [InlineData("lfs.extension.orchard.priority")]
    [InlineData("lfs.customTransfer.orchard.concurrent")]
    [InlineData("lfs.url")]
    public async Task WhatIsNoProgramIsNotMarked(string key) => (await ShownAsync(key, "program")).RunsProgram.ShouldBeFalse();

    [Theory]
    [InlineData("gui.recentRepo")]
    [InlineData("core.gitProxy")]
    [InlineData("sendemail.to")]
    [InlineData("sendemail.work.to")]
    [InlineData("format.headers")]
    [InlineData("hook.check.event")]
    [InlineData("receive.procReceiveRefs")]
    [InlineData("uploadpack.blobPackfileUri")]
    [InlineData("pack.preferBitmapTips")]
    public async Task ValuesThatGitAddsUpAreNotOverridden(string key)
    {
        Write(key, "one");
        Write(key, "two");

        SettingsListing.Of(await ReadAsync(), origin => origin).ShouldAllBe(setting => !setting.IsOverridden);
    }

    private async Task<ListedSetting> ShownAsync(string key, string value)
    {
        File.Delete(Path.Combine(_directory, "config"));
        Write(key, value);
        return SettingsListing.Of(await ReadAsync(), origin => origin).ShouldHaveSingleItem();
    }

    private void Write(string key, string value) => GitCli.Expect(_directory, null, "config", "--file", "config", "--add", key, value);

    private async Task<IReadOnlyList<ConfigEntry>> ReadAsync()
    {
        var trial = new SettingsTrial(Runners.Create(), _directory, searchEnd: null);
        await trial.StartAsync(await File.ReadAllBytesAsync(Path.Combine(_directory, "config"), Token), Token);
        return await trial.ListAsync(Token);
    }
}
