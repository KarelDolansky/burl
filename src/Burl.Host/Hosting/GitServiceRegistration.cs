using Burl.Core.Content;
using Burl.Core.Diff;
using Burl.Core.Files;
using Burl.Core.Git;
using Burl.Core.GitSettings;
using Burl.Core.History;
using Burl.Core.Processes;
using Burl.Core.Repair;
using Burl.Core.Repositories;
using Burl.Core.SharedIndexes;
using Burl.Core.Ssh;
using Burl.Core.Staging;
using Burl.Core.Storage;
using Burl.Core.Trust;
using Burl.Core.Watching;
using Burl.Core.Writing;
using Burl.Host.Features.Remotes;
using Burl.Host.Features.Repositories;
using Microsoft.Extensions.Options;

namespace Burl.Host.Hosting;

internal static class GitServiceRegistration
{
    /// <summary>The git layer: runner, object cache, trust, repository registry, watchers, writer, content reading and buffer diffs.</summary>
    public static IServiceCollection AddGit(this IServiceCollection services)
    {
        services.AddOptionsWithValidateOnStart<GitOptions, GitOptionsValidator>()
            .BindConfiguration(GitOptions.SectionName);
        services.AddOptionsWithValidateOnStart<ContentOptions, ContentOptionsValidator>()
            .BindConfiguration(ContentOptions.SectionName);
        services.AddOptionsWithValidateOnStart<HistoryOptions, HistoryOptionsValidator>()
            .BindConfiguration(HistoryOptions.SectionName);
        services.AddOptionsWithValidateOnStart<SshOptions, SshOptionsValidator>()
            .BindConfiguration(SshOptions.SectionName);
        services.AddOptionsWithValidateOnStart<WatcherOptions, WatcherOptionsValidator>()
            .BindConfiguration(WatcherOptions.SectionName);
        services.AddOptionsWithValidateOnStart<DiscardBackupOptions, DiscardBackupOptionsValidator>()
            .BindConfiguration("Burl:DiscardBackups")
            .Configure<AppPaths>((options, paths) => options.Directory = paths.DiscardBackupDirectory);
        services.AddOptionsWithValidateOnStart<RepairOptions, RepairOptionsValidator>()
            .BindConfiguration("Burl:Repairs")
            .Configure<AppPaths>((options, paths) => options.Directory = paths.RepairDirectory);
        services.AddOptionsWithValidateOnStart<SettingsBackupOptions, SettingsBackupOptionsValidator>()
            .BindConfiguration("Burl:GitSettings")
            .Configure<AppPaths>((options, paths) => options.Directory = paths.GitSettingsDirectory);
        services.AddOptionsWithValidateOnStart<BackgroundFetchOptions, BackgroundFetchOptionsValidator>()
            .BindConfiguration(BackgroundFetchOptions.SectionName);
        services.AddOptionsWithValidateOnStart<TrustStoreOptions, TrustStoreOptionsValidator>()
            .Configure<AppPaths>((options, paths) => options.FilePath = paths.TrustStoreFile);

        services.AddSingleton<ISystemEnvironment, ProcessSystemEnvironment>();
        services.AddSingleton<ExecutableLocator>();
        services.AddSingleton<GitProgram>();
        services.AddSingleton<SshProgram>();
        services.AddSingleton<IGitRunner, LocalGitRunner>();
        services.AddSingleton<GitEnvironment>();
        services.AddSingleton<SshConnections>();
        services.AddSingleton<SshGitRunners>();
        services.AddSingleton<GitObjectCache>();
        services.AddSingleton<IRepositoryTrustStore, JsonRepositoryTrustStore>();
        services.AddSingleton<RepositoryTrust>();
        services.AddSingleton<IPathProbe, PathProbe>();
        services.AddSingleton<RepositoryOpener>();
        services.AddSingleton<RepositoryRegistry>();
        services.AddSingleton<IDirectoryWatching, SystemDirectoryWatching>();
        services.AddSingleton<RepositoryWatchers>();
        services.AddSingleton<IFreeSpace, FreeSpace>();
        services.AddSingleton<RepositoryWriter>();
        services.AddSingleton<RepositoryCreator>();
        services.AddSingleton<SharedIndexService>();
        services.AddSingleton<OperationProgressHub>();
        services.AddHostedService<BackgroundFetchService>();
        services.AddSingleton<DiscardBackupStore>();
        services.AddSingleton<RepairStore>();
        services.AddSingleton<RepairService>();
        services.AddSingleton<HeadRepair>();
        services.AddSingleton<SettingsBackupStore>();
        services.AddSingleton<GitSettingsService>();
        services.AddHostedService<BackupCleanup>();
        services.AddSingleton<FileContentReader>();
        services.AddSingleton<SessionTempDirectory>();
        services.AddSingleton<BufferDiffService>();
        services.AddSingleton<ShownDiffService>();
        services.AddSingleton<FilePairService>();
        services.AddSingleton<HistoryCache>();
        services.AddSingleton<IValidateOptions<ContentOptions>, FallbackEncodingValidator>();
        return services;
    }
}
