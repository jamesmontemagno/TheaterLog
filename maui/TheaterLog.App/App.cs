using TheaterLog.App.Design;
using TheaterLog.App.Pages;
using TheaterLog.App.Services;

namespace TheaterLog.App;

public sealed class App : Application
{
    private readonly SessionHost host;
    private readonly AppNavigator navigator;

    public App(SessionHost host, AppNavigator navigator)
    {
        this.host = host;
        this.navigator = navigator;
        Themes.Load(RequestedTheme);
        UserAppTheme = Themes.NativeTheme;
        Resources = Theme.CreateResources();
        RequestedThemeChanged += async (_, _) => await navigator.RefreshSystemThemeAsync();
    }

    /// <summary>Raised when the app leaves the foreground, so open editors can persist their drafts.</summary>
    public static event Action? Backgrounded;

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var window = new Window(new LaunchPage()) { Title = "TheaterLog" };
        window.Stopped += (_, _) =>
        {
            Backgrounded?.Invoke();
            host.SetForeground(false);
        };
        window.Resumed += async (_, _) =>
        {
            host.SetForeground(true);
            await navigator.RefreshSystemThemeAsync();
        };
        navigator.Attach(window);
        _ = navigator.StartAsync();
        ReportDemoError();
        return window;
    }

    // Sentry demo: intentional handled error so the Sentry project has an event. Remove after the demo.
    private static void ReportDemoError()
    {
        SentrySdk.CaptureMessage("Last sync timestamp is missing; using the launch time", SentryLevel.Warning);
        try
        {
            _ = int.Parse("never", System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (FormatException exception)
        {
            SentrySdk.CaptureException(exception);
        }
    }
}
