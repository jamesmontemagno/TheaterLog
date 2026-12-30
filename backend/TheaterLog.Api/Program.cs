using Azure.Identity;
using Microsoft.ApplicationInsights.Extensibility;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.ApplicationInsights;
using Sentry;
using TheaterLog;

var sentryDsn = Environment.GetEnvironmentVariable("SENTRY_DSN");
var builder = new HostBuilder().ConfigureFunctionsWorkerDefaults();
if (!string.IsNullOrWhiteSpace(sentryDsn))
{
    builder.UseSentry(options =>
    {
        options.Dsn = sentryDsn;
        options.SendDefaultPii = false;
        options.TracesSampleRate = 1.0;
        options.EnableLogs = true;
        options.CaptureFailedRequests = false;
        // Only clients continue traces into this API; never send trace headers to TMDB.
        options.TracePropagationTargets.Clear();
    });
}

var host = builder
    .ConfigureLogging(logging => logging
        .AddFilter<ApplicationInsightsLoggerProvider>("", LogLevel.None)
        // Framework categories can include URLs; only TheaterLog's own entries become Sentry logs.
        .AddFilter("Microsoft", LogLevel.Warning)
        .AddFilter("System", LogLevel.Warning)
        .AddFilter("Azure", LogLevel.Warning))
    .ConfigureServices(services =>
    {
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IStore, TableStore>();
        services.AddSingleton<InviteCodes>();
        services.AddSingleton<Throttle>();
        services.AddSingleton<DirectoryService>();
        services.AddSingleton<DiaryService>();
        services.AddSingleton(new HttpClient { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 1_000_000 });
        services.AddSingleton<IMovies, TmdbMovies>();
        services.AddSingleton<GroupQueries>();
        services.AddSingleton<WishlistService>();
        services.AddSingleton<IPushSender, NotificationHubSender>();
        services.AddSingleton<PushService>();
        services.AddSingleton<MovieCacheMaintenance>();
        services.AddApplicationInsightsTelemetryWorkerService(options =>
        {
            options.EnableDependencyTrackingTelemetryModule = false;
            options.EnablePerformanceCounterCollectionModule = false;
            options.EnableEventCounterCollectionModule = false;
            options.EnableQuickPulseMetricStream = false;
            options.EnableHeartbeat = false;
            options.EnableAdaptiveSampling = false;
        });
        // The isolated worker sends these events directly, independently of the Functions host.
        if (string.Equals(Environment.GetEnvironmentVariable("APPLICATIONINSIGHTS_AUTHENTICATION_STRING"),
                "Authorization=AAD", StringComparison.OrdinalIgnoreCase))
        {
            services.Configure<TelemetryConfiguration>(configuration =>
                configuration.SetAzureTokenCredential(new ManagedIdentityCredential(ManagedIdentityId.SystemAssigned)));
        }
        services.AddApplicationInsightsTelemetryProcessor<SafeTelemetryProcessor>();
        services.AddSingleton<IAppEvents, AppEvents>();
    })
    .Build();
_ = host.Services.GetRequiredService<IPushSender>();
await host.RunAsync();
