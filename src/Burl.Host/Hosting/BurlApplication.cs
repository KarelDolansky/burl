using System.Net;
using System.Text.Json.Serialization;
using Burl.Core.Storage;
using Burl.Host.Cli;
using Burl.Host.Editor;
using Burl.Host.Features.App;
using Burl.Host.Features.AppState;
using Burl.Host.Features.Difftool;
using Burl.Host.Features.Editor;
using Burl.Host.Features.Events;
using Burl.Host.Features.GitHub;
using Burl.Host.Features.Remotes;
using Burl.Host.Features.Repositories;
using Burl.Host.Features.Settings;
using Burl.Host.Features.Updates;
using Burl.Host.Frontend;
using Burl.Host.GitHub;
using Burl.Host.Instance;
using Burl.Host.Security;
using Burl.Host.Shell;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Server.Kestrel.Transport.Sockets;
using Microsoft.Extensions.Options;
using Scalar.AspNetCore;

namespace Burl.Host.Hosting;

/// <summary>Composition root of the local server.</summary>
internal static partial class BurlApplication
{
    /// <summary>
    /// The history can be limited to many paths, and one path of 4 KiB takes up to three times that in a URL; Kestrel's
    /// own limit is 8 KiB.
    /// </summary>
    private const int MaxRequestLineBytes = 1024 * 1024;

    /// <param name="options">Validated command-line options.</param>
    /// <param name="launch">The launch so far, whose configuration and instance lock the application takes over.</param>
    /// <param name="configure">Runs after all registrations, so it can replace services and add configuration (tests).</param>
    public static WebApplication Build(LaunchOptions options, LaunchServices? launch = null, Action<WebApplicationBuilder>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(options);

        // Content root is the install directory: the current directory is the user's repository. The empty builder leaves
        // out what a local server for one user has no use for, which takes a noticeable part of the start.
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions
        {
            EnvironmentName = BurlConfiguration.EnvironmentName,
            ContentRootPath = AppContext.BaseDirectory,
        });
        builder.Configuration.AddConfiguration(launch?.Configuration ?? BurlConfiguration.Read());
        builder.Host.UseDefaultServiceProvider((context, provider) =>
            provider.ValidateScopes = provider.ValidateOnBuild = context.HostingEnvironment.IsDevelopment());
        builder.WebHost.UseKestrelCore().ConfigureKestrel(kestrel =>
        {
            kestrel.Listen(IPAddress.Loopback, options.Port ?? 0);
            kestrel.Limits.MaxRequestBufferSize = 2 * MaxRequestLineBytes;
            kestrel.Limits.MaxRequestLineSize = MaxRequestLineBytes;
        });
        builder.Services.AddRoutingCore();

        builder.Services.AddFileLogging(builder.Configuration);

        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(provider => AppPaths.FromConfiguration(
            provider.GetRequiredService<IConfiguration>(),
            options.SmokeTest ? provider.GetRequiredService<SessionTempDirectory>() : null));
        builder.Services.AddSingleton<AppInfo>();
        builder.Services.AddSingleton<ExitCode>();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<StartUrlFactory>();
        builder.Services.AddSingleton<AppNotifications>();
        builder.Services.AddSingleton<WindowCloseGuard>();
        builder.Services.AddSingleton<LaunchRequests>();
        builder.Services.AddSingleton<LaunchRequestResolver>();
        if (launch is null)
        {
            builder.Services.AddSingleton<SingleInstance>();
        }
        else
        {
            builder.Services.AddSingleton(launch.Instance);
        }

        builder.Services.AddSingleton(provider => InstanceEndpoint.For(provider.GetRequiredService<AppPaths>().InstanceDirectory));
        builder.Services.AddHostedService<InstanceServer>();
        builder.Services.AddSingleton<DamagedFiles>();
        builder.Services.AddSingleton<IDamagedFiles>(provider => provider.GetRequiredService<DamagedFiles>());
        builder.Services.AddSingleton<SettingsStore>();
        builder.Services.AddSingleton<AppStateStore>();
        builder.Services.AddSingleton<TabRestorer>();
        builder.Services.AddSingleton<CommitDraftStore>();
        builder.Services.AddSingleton<EditorResolver>();
        builder.Services.AddSingleton<IProcessStarter, ProcessStarter>();
        builder.Services.AddSingleton<ExternalEditor>();
        builder.Services.AddSingleton<FolderOpener>();
        builder.Services.AddSingleton<WebPageOpener>();

        builder.Services.AddGit();
        builder.Services.AddGitHub();
        builder.Services.AddProblemDetails();
        builder.Services.AddValidation();
        builder.Services.AddExceptionHandler<GitExceptionHandler>();
        builder.Services.ConfigureHttpJsonOptions(json =>
        {
            json.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
            json.SerializerOptions.NumberHandling = JsonNumberHandling.Strict;
        });

        builder.Services.AddOptions<FrontendOptions>()
            .BindConfiguration(FrontendOptions.SectionName)
            .ValidateOnStart();
        builder.Services.AddSingleton<IValidateOptions<FrontendOptions>, FrontendOptionsValidator>();
        builder.Services.AddSingleton<FrontendReadySignal>();

        builder.Services.AddOptions<UpdateOptions>()
            .BindConfiguration(UpdateOptions.SectionName)
            .ValidateOnStart();
        builder.Services.AddSingleton<IValidateOptions<UpdateOptions>, UpdateOptionsValidator>();
        builder.Services.AddSingleton<IAppUpdater, VelopackUpdater>();
        builder.Services.AddSingleton<UpdateService>();
        if (options.Difftool is null)
        {
            builder.Services.AddHostedService(provider => provider.GetRequiredService<UpdateService>());
        }

        builder.Services.AddSingleton<SessionToken>();
        builder.Services.AddSingleton<LoopbackListener>();
        builder.Services.AddSingleton<ILocalEndpoint>(provider => provider.GetRequiredService<LoopbackListener>());
        builder.Services.AddOptions<SocketTransportOptions>()
            .Configure<LoopbackListener>((transport, listener) => transport.CreateBoundListenSocket = _ => listener.Socket);
        builder.Services.AddSingleton<SessionCookie>();
        // Not AddAuthentication: it also keeps data protection keys in the user's profile, which nothing here uses.
        builder.Services.AddAuthenticationCore(authentication => authentication.DefaultScheme = SessionAuthenticationHandler.SchemeName);
        builder.Services.AddWebEncoders();
        new AuthenticationBuilder(builder.Services)
            .AddScheme<AuthenticationSchemeOptions, SessionAuthenticationHandler>(SessionAuthenticationHandler.SchemeName, null);
        builder.Services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

        builder.Services.AddOpenApi(openApi =>
        {
            openApi.CreateSchemaReferenceId = new SchemaReferenceIds().Create;
            openApi.AddDocumentTransformer((document, _, _) =>
            {
                document.Info.Title = "Burl local API";
                document.Info.Version = "v1";
                return Task.CompletedTask;
            });
        });

        if (options.Browser)
        {
            builder.Services.AddSingleton<BrowserShell>();
            builder.Services.AddSingleton<IAppShell>(provider => provider.GetRequiredService<BrowserShell>());
            builder.Services.AddSingleton<IFolderPicker>(provider => provider.GetRequiredService<BrowserShell>());
        }
        else
        {
            builder.Services.AddSingleton<PhotinoShell>();
            builder.Services.AddSingleton<IAppShell>(provider => provider.GetRequiredService<PhotinoShell>());
            builder.Services.AddSingleton<IFolderPicker>(provider => provider.GetRequiredService<PhotinoShell>());
        }

        if (options.SmokeTest)
        {
            builder.Services.AddHostedService<SmokeTestService>();
        }

        configure?.Invoke(builder);

        var app = builder.Build();
        Configure(app);
        foreach (var file in launch?.DamagedFiles ?? [])
        {
            app.Services.GetRequiredService<DamagedFiles>().Report(file);
        }

        return app;
    }

    private static void Configure(WebApplication app)
    {
        app.UseMiddleware<SecurityHeadersMiddleware>();
        app.UseMiddleware<RequestOriginMiddleware>();
        app.UseExceptionHandler();
        app.UseRouting();
        app.UseAuthentication();
        // The fallback policy also protects the static files below: every request needs the session.
        app.UseAuthorization();
        app.UseMiddleware<CurrentRepositoryMiddleware>();

        app.MapSessionEndpoints();
        app.MapAppEndpoints();
        app.MapUpdateEndpoints();
        app.MapSettingsEndpoints();
        app.MapGitSettingsEndpoints();
        app.MapAppStateEndpoints();
        app.MapRepositoryEndpoints();
        app.MapEventsEndpoints();
        app.MapEditorEndpoints();
        app.MapEncodingEndpoints();
        app.MapHistoryEndpoints();
        app.MapFileEndpoints();
        app.MapChangeEndpoints();
        app.MapCommitDraftEndpoints();
        app.MapBranchWriteEndpoints();
        app.MapRepairEndpoints();
        app.MapRemoteEndpoints();
        app.MapRepositoryCreationEndpoints();
        app.MapStashWriteEndpoints();
        app.MapOperationEndpoints();
        app.MapFavouriteEndpoints();
        app.MapSharedIndexEndpoints();
        app.MapBranchEndpoints();
        app.MapCompareEndpoints();
        app.MapDifftoolEndpoints();
        app.MapGitHubEndpoints();
        app.MapOpenApi();
        if (app.Environment.IsDevelopment())
        {
            app.MapScalarApiReference();
        }

        app.MapFallback("/api/{**path}", context =>
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return Task.CompletedTask;
        });

        var frontend = app.Services.GetRequiredService<IOptions<FrontendOptions>>().Value;
        if (frontend.DevServerUrl is null)
        {
            ServeEmbeddedFrontend(app);
        }
    }

    private static void ServeEmbeddedFrontend(WebApplication app)
    {
        var files = EmbeddedFrontend.TryOpen();
        if (files is null)
        {
            LogFrontendMissing(app.Logger);
            return;
        }

        app.UseStaticFiles(new StaticFileOptions { FileProvider = files });
        app.MapFallbackToFile("index.html", new StaticFileOptions { FileProvider = files });
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "This build contains no frontend; run 'pnpm build' and rebuild")]
    private static partial void LogFrontendMissing(ILogger logger);
}
