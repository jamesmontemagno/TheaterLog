using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TheaterLog;

var host = new HostBuilder()
    .ConfigureFunctionsWorkerDefaults()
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
    })
    .Build();
await host.RunAsync();
