using System.Reflection;
using Microsoft.Extensions.Logging;
using TheaterLog.Client;

namespace TheaterLog.App;

public partial class App : Application
{
    private readonly ILogger<App> logger;
    private readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(30)
    };

    public App(ILogger<App> logger)
    {
        InitializeComponent();
        UserAppTheme = AppTheme.Dark;
        this.logger = logger;
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var window = new Window(new ContentPage());
        OpenClient(window);
        window.Resumed += async (_, _) =>
        {
            if (window.Page is TheaterShell shell) await shell.RefreshCurrentAsync();
        };
        return window;
    }

    private void OpenClient(Window window)
    {
        var configured = typeof(App).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a => a.Key == "TheaterLogApiUrl").Value!;
        var endpoint = Preferences.Default.Get("api_endpoint", configured);
        try
        {
            var session = new ClientSession(new ApiClient(http, endpoint), new IdentityVault(),
                new SqliteStateStore(
                    Path.Combine(FileSystem.AppDataDirectory, "theaterlog.db3"),
                    Path.Combine(FileSystem.AppDataDirectory, "diary.json")));
            var ui = new ClientUi(session, logger);
            window.Page = new StartupPage(ui, () =>
            {
                window.Page = session.Identity is null
                    ? new NavigationPage(new WelcomePage(ui, () => window.Page = new TheaterShell(ui)))
                    : new TheaterShell(ui);
            });
        }
        catch (ArgumentException)
        {
            var input = new Entry { Text = endpoint, Keyboard = Keyboard.Url, AutomationId = "ApiEndpoint" };
            var error = new Label { TextColor = Color.FromArgb("#FFB4AB") };
            var save = new Button { Text = "Use this API", AutomationId = "SaveEndpoint" };
            save.Clicked += (_, _) =>
            {
                try
                {
                    _ = new ApiClient(http, input.Text ?? "");
                    Preferences.Default.Set("api_endpoint", input.Text);
                    OpenClient(window);
                }
                catch (ArgumentException ex) { error.Text = ex.Message; }
            };
            window.Page = new ContentPage
            {
                Title = "Connect TheaterLog",
                Content = new ScrollView
                {
                    Content = new VerticalStackLayout
                    {
                        Padding = 24, Spacing = 16,
                        Children =
                        {
                            Ui.Heading("Your diary, your circle"),
                            Ui.Note("Enter your deployed HTTPS API URL, including /api/v1. No TMDB token belongs in this app."),
                            input, error, save
                        }
                    }
                }
            };
        }
    }
}
