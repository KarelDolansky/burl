namespace Burl.Core.Committing;

/// <summary>Recognises output of git that says a commit or tag could not be signed because nobody unlocked the key.</summary>
public static class SigningFailure
{
    /// <summary>What the user can do about it; the messages of gpg and ssh-keygen do not say it.</summary>
    public const string Advice =
        "Signing failed. If the key has a passphrase, unlock it in gpg-agent or ssh-agent first: git started by Burl has no terminal to ask for it.";

    /// <summary>gpg can fail for other reasons too, which its output names; ssh-keygen says this only about the passphrase.</summary>
    private static readonly string[] Messages = ["gpg failed to sign the data", "incorrect passphrase supplied to decrypt private key"];

    /// <param name="output">The standard error of git in the C locale.</param>
    public static bool IsIn(string output) => Messages.Any(message => output.Contains(message, StringComparison.Ordinal));
}
