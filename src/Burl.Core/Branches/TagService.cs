using System.Text;
using System.Text.RegularExpressions;
using Burl.Core.Git;
using Burl.Core.Repositories;
using Burl.Core.Writing;

namespace Burl.Core.Branches;

/// <summary>Creates and deletes tags.</summary>
public static partial class TagService
{
    private static readonly IReadOnlySet<int> VerifyExitCodes = new HashSet<int> { 0, 1, 128 };

    /// <summary>Tags a commit: with a message as an annotated tag, which has an author and a date, else as a plain name.</summary>
    /// <param name="writer">Runs the write.</param>
    /// <param name="repository">The repository.</param>
    /// <param name="name">The new tag's name.</param>
    /// <param name="commit">Object id of the commit.</param>
    /// <param name="message">Message of an annotated tag; null or blank for a plain one.</param>
    /// <param name="cancellationToken">Cancels the write until it starts.</param>
    /// <exception cref="ArgumentException">The name is not valid, or the commit is not one of the repository.</exception>
    /// <exception cref="IdentityMissingException">An annotated tag needs <c>user.name</c> and <c>user.email</c>.</exception>
    /// <exception cref="GitRefusedException">git refused, for example because the tag exists.</exception>
    public static Task CreateAsync(
        RepositoryWriter writer,
        RepositoryContext repository,
        string name,
        string commit,
        string? message,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(commit);
        RefName.ValidateTag(name);
        if (!ObjectId().IsMatch(commit))
        {
            throw new ArgumentException($"'{commit}' is not a commit id.", nameof(commit));
        }

        return writer.RunAsync(
            repository,
            async (session, token) =>
            {
                if (!await ExistsAsync(session, commit + "^{commit}", token))
                {
                    throw new ArgumentException($"'{commit}' is not a commit of this repository.", nameof(commit));
                }

                if (string.IsNullOrWhiteSpace(message))
                {
                    await RefusableAsync(session, ["tag", "--no-sign", name, commit], WriteInput.None, token);
                    return;
                }

                using var input = new MemoryStream(Encoding.UTF8.GetBytes(message));
                await RefusableAsync(
                    session,
                    ["tag", "--annotate", "--cleanup=whitespace", "--file=-", name, commit],
                    WriteInput.None with { StandardInput = input },
                    token);
            },
            cancellationToken);
    }

    /// <summary>Deletes a tag of this repository; one that was pushed stays on the remote.</summary>
    /// <param name="writer">Runs the write.</param>
    /// <param name="repository">The repository.</param>
    /// <param name="name">The tag's name.</param>
    /// <param name="cancellationToken">Cancels the write until it starts.</param>
    /// <exception cref="ArgumentException">There is no such tag.</exception>
    /// <exception cref="GitRefusedException">git refused.</exception>
    public static Task DeleteAsync(RepositoryWriter writer, RepositoryContext repository, string name, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        RefName.ValidateTag(name);
        return writer.RunAsync(
            repository,
            async (session, token) =>
            {
                if (!await ExistsAsync(session, "refs/tags/" + name, token))
                {
                    throw new ArgumentException($"There is no tag '{name}'.", nameof(name));
                }

                await RefusableAsync(session, ["tag", "--delete", name], WriteInput.None, token);
            },
            cancellationToken);
    }

    private static async Task<bool> ExistsAsync(WriteSession session, string revision, CancellationToken cancellationToken) =>
        (await session.ReadAsync(["rev-parse", "--verify", "--quiet", revision], VerifyExitCodes, cancellationToken)).ExitCode == 0;

    private static async Task RefusableAsync(WriteSession session, IReadOnlyList<string> command, WriteInput input, CancellationToken cancellationToken)
    {
        try
        {
            await session.RunAsync(command, input, cancellationToken);
        }
        catch (GitCommandFailedException failed) when (IdentityMissingException.IsIdentityFailure(failed.StandardError))
        {
            throw new IdentityMissingException(failed);
        }
        catch (GitCommandFailedException failed)
        {
            throw new GitRefusedException(failed.StandardError.Trim(), failed);
        }
    }

    [GeneratedRegex("^[0-9a-f]{4,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex ObjectId();
}
