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
    });
}

var host = builder
    .ConfigureLogging(logging => logging.AddFilter<ApplicationInsightsLoggerProvider>("", LogLevel.None))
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
        services.AddApplicationInsightsTelemetryProcessor<SafeTelemetryProcessor>();
        services.AddSingleton<IAppEvents, AppEvents>();
    })
    .Build();
await host.RunAsync();
