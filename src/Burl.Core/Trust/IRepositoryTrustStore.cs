namespace Burl.Core.Trust;

/// <summary>Repositories the user allowed to run the commands their config defines, by absolute path.</summary>
public interface IRepositoryTrustStore
{
    Task<bool> IsTrustedAsync(string repositoryPath, CancellationToken cancellationToken);

    Task<IReadOnlyList<string>> ListAsync(CancellationToken cancellationToken);

    Task TrustAsync(string repositoryPath, CancellationToken cancellationToken);

    Task RevokeAsync(string repositoryPath, CancellationToken cancellationToken);
}
