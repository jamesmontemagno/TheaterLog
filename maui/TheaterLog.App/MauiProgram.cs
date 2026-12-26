using Microsoft.Extensions.Logging;
using Sentry.Maui;
using TheaterLog.App.Design;
using TheaterLog.App.Pages;
using TheaterLog.App.Services;
#if DEBUG
using Microsoft.Maui.DevFlow.Agent;
#endif

namespace TheaterLog.App;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder()
            .UseMauiApp<App>()
            .ConfigureFonts(fonts =>
            {
                fonts.AddFont("MaterialSymbolsRounded.ttf", Fonts.Symbols);
                fonts.AddFont("MaterialSymbolsRoundedFilled.ttf", Fonts.SymbolsFilled);
                fonts.AddFont("RobotoSerif-SemiBold.ttf", Fonts.RobotoSerif);
            })
            .UseBorderlessTextInputs()
            .UsePlainImageViews();

        var sentryDsn = AppConfig.SentryDsn;
        if (!string.IsNullOrWhiteSpace(sentryDsn))
        {
            builder.UseSentry(options =>
            {
                options.Dsn = sentryDsn;
                options.SendDefaultPii = false;
                options.TracesSampleRate = 1.0;
                options.EnableLogs = true;
                // API calls are traced by SentryHttpTelemetry with identifier-free routes.
                options.CaptureFailedRequests = false;
                options.TracePropagationTargets.Clear();
            });
        }

        builder.ConfigureMauiHandlers(handlers => handlers.AddHandler<CircleSections, CircleSectionsHandler>());

        builder.Services.AddSingleton<SessionHost>();
        builder.Services.AddSingleton<AppNavigator>();
        builder.Services.AddTransient<MainShell>();
        builder.Services.AddTransient<WelcomePage>();
        builder.Services.AddTransient<CirclePage>();
        builder.Services.AddTransient<DiscoverPage>();
        builder.Services.AddTransient<LogPage>();
        builder.Services.AddTransient<DiaryPage>();
        Route<MovieDetailPage>(builder, Routes.Movie);
        Route<EditorPage>(builder, Routes.Editor);
        Route<SettingsPage>(builder, Routes.Settings);
        Route<ManageCirclesPage>(builder, Routes.ManageCircles);
        Route<CircleDetailsPage>(builder, Routes.CircleDetails);
        Route<GroupSetupPage>(builder, Routes.GroupSetup);
        Route<ConflictsPage>(builder, Routes.Conflicts);
        Route<RecoverPage>(builder, Routes.Recover);
        Route<RecoveryCodePage>(builder, Routes.RecoveryCode);
        Route<LicensesPage>(builder, Routes.Licenses);
        Route<FavoritesPage>(builder, Routes.Favorites);
        Route<WrappedPage>(builder, Routes.Wrapped);

#if DEBUG
        builder.Logging.AddDebug();
        builder.AddMauiDevFlowAgent();
#endif
        return builder.Build();
    }

    private static void Route<T>(MauiAppBuilder builder, string route) where T : Page
    {
        builder.Services.AddTransient<T>();
        Routing.RegisterRoute(route, typeof(T));
    }
}
